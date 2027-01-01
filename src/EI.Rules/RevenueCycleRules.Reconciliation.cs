using EI.Domain;

namespace EI.Rules;

public enum RevenueTransferAction
{
    Send,
    Received,
    Rejected,
    Uncertain
}

public sealed record RevenueTransferRequest(
    RevenueScope Scope,
    RevenueTransferAction Action,
    string AttemptId,
    string? Destination,
    string? Detail,
    DateTimeOffset KnownAt,
    bool AfterCorrection = false);

public sealed record RevenueReversalRequest(
    RevenueScope Scope,
    string SubmissionId,
    string ReversalId,
    decimal Amount,
    string Reason,
    string EvidenceId,
    bool EvidenceVerified,
    DateTimeOffset EffectiveAt,
    DateTimeOffset KnownAt);

public sealed record RevenueResolution(
    RevenueScope Scope,
    int ReviewedRevision,
    string Disposition,
    string Reason,
    string EvidenceId,
    bool EvidenceVerified,
    DateTimeOffset KnownAt);

// What happens to a claim after submission. Every step records what a person
// already did outside EISC. Nothing here sends a claim or moves money.
public sealed partial record RevenueLine
{
    public static readonly IReadOnlyList<string> Dispositions =
        Array.AsReadOnly(new[]
        {
            "difference_accepted",
            "settled_with_payer"
        });

    public IReadOnlyList<RevenueTransfer> Transfers { get; private init; } =
        Array.Empty<RevenueTransfer>();

    public IReadOnlyList<RevenueReversalRequest> Reversals { get; private init; } =
        Array.Empty<RevenueReversalRequest>();

    public RevenueResolution? Resolution { get; private init; }

    public decimal ReversedAmount => Reversals.Sum(r => r.Amount);

    // PaidAmount keeps every remittance as it was received.
    public decimal NetPaidAmount => PaidAmount - ReversedAmount;

    /// <summary>
    /// Records one attempt to deliver the claim by hand, or its outcome. A new
    /// attempt needs a rejected predecessor, so that an uncertain attempt can
    /// never become a second claim. A received attempt is followed by a new one
    /// only after the correction of the payer's rejection or denial.
    /// </summary>
    public RevenueLine RecordTransfer(RevenueTransferRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireScope(request.Scope);
        RequireSubmittedClaim();
        RequireChronology(request.KnownAt);

        var last = Transfers.Count == 0 ? null : Transfers[^1];

        if (request.Action == RevenueTransferAction.Send)
        {
            if (last is not null &&
                last.Status != RevenueTransferStatus.Rejected &&
                !(request.AfterCorrection && last.Status == RevenueTransferStatus.Received))
                throw new InvalidOperationException(
                    "The previous attempt must be rejected first.");

            if (Transfers.Any(t => t.AttemptId == request.AttemptId))
                throw new InvalidOperationException(
                    "Transfer attempt already recorded.");

            var sent = RevenueTransfer.Prepare(
                Scope.AgencyId,
                Scope.CaseId,
                Id,
                Submission!.Request.SubmissionId,
                request.Destination!,
                request.AttemptId,
                request.KnownAt).Sent(request.KnownAt);

            return WithTransfers(Transfers.Append(sent), request.KnownAt);
        }

        if (last is null || last.AttemptId != request.AttemptId)
            throw new InvalidOperationException(
                "Only the latest attempt can receive an outcome.");

        var uncertain =
            last.Status == RevenueTransferStatus.ReconciliationRequired;

        var next = request.Action switch
        {
            RevenueTransferAction.Received => uncertain
                ? last.Reconcile(request.Detail!, request.KnownAt)
                : last.Acknowledge(request.Detail!, request.KnownAt),
            RevenueTransferAction.Rejected => uncertain
                ? last.ConfirmNotReceived(request.Detail!, request.KnownAt)
                : last.Reject(request.Detail!, request.KnownAt),
            RevenueTransferAction.Uncertain =>
                last.MarkUncertain(request.Detail!, request.KnownAt),
            _ => throw new ArgumentException("Unsupported transfer action.")
        };

        return WithTransfers(
            Transfers.SkipLast(1).Append(next), request.KnownAt);
    }

    /// <summary>
    /// Records money that the payer took back. The original remittance stays.
    /// </summary>
    public RevenueLine Reverse(RevenueReversalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireScope(request.Scope);
        RequireSubmittedClaim();
        RequireChronology(request.KnownAt);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ReversalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);

        if (!request.EvidenceVerified ||
            string.IsNullOrWhiteSpace(request.EvidenceId) ||
            request.SubmissionId != Submission!.Request.SubmissionId)
            throw new InvalidOperationException(
                "Applicable reversal evidence is required.");

        if (Reversals.Any(r => r.ReversalId == request.ReversalId))
            throw new InvalidOperationException(
                "Reversal already recorded.");

        if (!ValidMoney(request.Amount) ||
            request.Amount == 0m ||
            request.Amount > NetPaidAmount)
            throw new InvalidOperationException(
                "Reversal amount is invalid.");

        if (request.EffectiveAt > request.KnownAt ||
            request.EffectiveAt < Payments.Min(p => p.EffectiveAt))
            throw new InvalidOperationException(
                "Reversal chronology is invalid.");

        return Advance(
            RevenueState.ReconciliationReview,
            request.KnownAt,
            "payment_reversed") with
        {
            Reversals = Array.AsReadOnly(
                Reversals.Append(request).ToArray()),
            Resolution = null
        };
    }

    /// <summary>
    /// Ends the review of a payment difference or a correction. The decision
    /// covers exactly the revision that the supervisor saw.
    /// </summary>
    public RevenueLine Close(RevenueResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        RequireScope(resolution.Scope);
        RequireState(
            RevenueState.ReconciliationReview,
            RevenueState.CorrectionReview);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolution.Reason);

        if (!Dispositions.Contains(
                resolution.Disposition, StringComparer.Ordinal))
            throw new ArgumentException("Unsupported disposition.");

        if (!resolution.EvidenceVerified ||
            string.IsNullOrWhiteSpace(resolution.EvidenceId) ||
            resolution.ReviewedRevision != Revision)
            throw new InvalidOperationException(
                "A decision on the current revision is required.");

        return Advance(RevenueState.Closed, resolution.KnownAt) with
        {
            Resolution = resolution
        };
    }

    // A transfer changes neither the financial state nor its open reasons.
    private RevenueLine WithTransfers(
        IEnumerable<RevenueTransfer> transfers,
        DateTimeOffset knownAt) =>
        Advance(State, knownAt, HoldReasons.ToArray()) with
        {
            Transfers = Array.AsReadOnly(transfers.ToArray())
        };

    // A closed correction review has no submission of its own.
    private void RequireSubmittedClaim()
    {
        RequireState(
            RevenueState.Submitted,
            RevenueState.RemittanceRecorded,
            RevenueState.Reconciled,
            RevenueState.ReconciliationReview,
            RevenueState.Closed);

        if (Submission is null)
            throw new InvalidOperationException(
                "A recorded submission is required.");
    }

    private static bool CorrectionEvidenceMatches(
        CaseEvent corrected,
        SignedBillingCorrection evidence) =>
        evidence.ReviewedAfterRecording
            ? corrected.SystemKnownAt <= evidence.KnownAt &&
              corrected.AuthorId == evidence.SignerId
            : corrected.SourceBlobId == evidence.EvidenceId &&
              corrected.SystemKnownAt >= evidence.KnownAt;
}
