using EI.Domain;

namespace EI.Rules;

public enum RevenueState
{
    Calculated,
    Held,
    Validated,
    Released,
    Submitted,
    RemittanceRecorded,
    Reconciled,
    ReconciliationReview,
    CorrectionReview,
    Closed
}

public enum PaymentOutcome
{
    Applied,
    Replay,
    ReviewRequired
}

public sealed record RevenueScope(
    string AgencyId,
    string CaseId,
    string LineId);

public sealed record RevenueServiceBinding(
    string CaseId,
    ServiceRecord Service,
    int AuthorizationVersion);

public sealed record RevenueEligibility(
    RevenueScope Scope,
    AuthorizationRecord Authorization,
    int AvailableUnits,
    string EvidenceId,
    bool EvidenceVerified,
    bool CredentialsVerified,
    bool DuplicateClear,
    bool TimingClear,
    DateTimeOffset KnownAt,
    // What is missing before anyone may bill the day: the billing entity, its
    // agreement and enrollment, the payer route or the people who did the work.
    IReadOnlyList<string>? AuthorityHolds = null,
    // The separate release checks and the filing clock. When given, the checks
    // replace the single credential answer of the eligibility approval.
    IReadOnlyList<string>? CheckHolds = null);

public sealed record RevenueSubmissionRequest(
    RevenueScope Scope,
    string SubmissionId,
    string IdempotencyKey,
    string EvidenceId,
    bool ApprovalVerified,
    DateTimeOffset EffectiveAt,
    DateTimeOffset KnownAt);

public sealed record RevenueSubmission(
    RevenueSubmissionRequest Request,
    int Units,
    decimal Amount,
    int ProposedRemainingUnits);

public sealed record RevenuePaymentRequest(
    RevenueScope Scope,
    string SubmissionId,
    string RemittanceId,
    string IdempotencyKey,
    decimal Amount,
    string EvidenceId,
    bool EvidenceVerified,
    DateTimeOffset EffectiveAt,
    DateTimeOffset KnownAt);

public sealed record RevenuePaymentDecision(
    RevenueLine Line,
    PaymentOutcome Outcome,
    string? Reason);

public sealed record SignedBillingCorrection(
    RevenueScope Scope,
    string PreviousEventId,
    string CorrectedEventId,
    string SignerId,
    string EvidenceId,
    bool SignatureVerified,
    bool SignerAuthorized,
    DateTimeOffset SignedAt,
    DateTimeOffset KnownAt,
    // A supervisor checked a correction that was already recorded. Without a
    // review, the signed document itself is the source of the corrected event.
    bool ReviewedAfterRecording = false);

public sealed record RevenueCorrectionReview(
    SignedBillingCorrection Evidence,
    decimal OriginalSubmittedAmount,
    decimal? OriginalPaidAmount,
    decimal CorrectedAmount)
{
    public decimal SubmittedDifference =>
        OriginalSubmittedAmount - CorrectedAmount;

    public decimal? PaidDifference =>
        OriginalPaidAmount is { } paid
            ? paid - CorrectedAmount
            : null;
}

// Pure immutable revenue-cycle state. No I/O, external transmission,
// database writes, payment initiation, or model invocation.
public sealed partial record RevenueLine
{
    private const decimal MaximumMoney =
        9999999999999999.99m;

    private RevenueLine() { }

    public string Id { get; private init; } = "";
    public BillingDayCalculation Calculation { get; private init; }
        = null!;

    public RevenueServiceBinding Binding { get; private init; }
        = null!;

    public AuthorizationRecord Authorization { get; private init; }
        = null!;

    public RecordStamp Stamp { get; private init; } = null!;

    public RevenueState State { get; private init; }

    public int Revision { get; private init; }

    public DateTimeOffset LastKnownAt { get; private init; }

    public IReadOnlyList<string> HoldReasons { get; private init; }
        = Array.Empty<string>();

    public RevenueSubmission? Submission { get; private init; }

    public IReadOnlyList<RevenuePaymentRequest> Payments
        { get; private init; } =
            Array.Empty<RevenuePaymentRequest>();

    public string? PreviousLineId { get; private init; }

    public RevenueCorrectionReview? Correction
        { get; private init; }

    public RevenueScope Scope =>
        new(Calculation.AgencyId, Calculation.CaseId, Id);

    public decimal PaidAmount => Payments.Sum(p => p.Amount);

    public decimal? ReconciliationDifference =>
        Submission is { } submission
            ? submission.Amount - NetPaidAmount
            : null;

    public static RevenueLine Create(
        string id,
        BillingDayCalculation calculation,
        RevenueServiceBinding binding,
        AuthorizationRecord authorization,
        RecordStamp stamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(calculation);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(binding.Service);
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(stamp);

        if (binding.CaseId != calculation.CaseId ||
            binding.Service.Stamp.AgencyId != calculation.AgencyId ||
            authorization.Stamp.AgencyId != calculation.AgencyId ||
            stamp.AgencyId != calculation.AgencyId)
            throw new ArgumentException(
                "Cross-case or cross-agency revenue binding.");

        if (stamp.CreatedAt < calculation.KnownAsOf)
            throw new ArgumentException(
                "Revenue line precedes its calculation snapshot.");

        return new RevenueLine
        {
            Id = id,
            Calculation = calculation,
            Binding = binding,
            Authorization = authorization,
            Stamp = stamp,
            State = RevenueState.Calculated,
            Revision = 1,
            LastKnownAt = stamp.CreatedAt
        };
    }

    public RevenueLine RefreshCalculation(
        BillingDayCalculation calculation,
        DateTimeOffset knownAt)
    {
        RequireState(
            RevenueState.Calculated,
            RevenueState.Held,
            RevenueState.Validated,
            RevenueState.Released);

        ArgumentNullException.ThrowIfNull(calculation);
        RequireChronology(knownAt);

        if (calculation.AgencyId != Calculation.AgencyId ||
            calculation.CaseId != Calculation.CaseId ||
            calculation.ChildId != Calculation.ChildId ||
            calculation.LocalDay != Calculation.LocalDay ||
            calculation.Activity != Calculation.Activity ||
            calculation.PolicySnapshot != Calculation.PolicySnapshot ||
            calculation.RateSnapshot != Calculation.RateSnapshot ||
            calculation.KnownAsOf < LastKnownAt ||
            calculation.KnownAsOf > knownAt)
            throw new InvalidOperationException(
                "Refreshed calculation binding mismatch.");

        return Advance(
            RevenueState.Calculated,
            knownAt) with
        {
            Calculation = calculation
        };
    }

    public RevenueLine Validate(RevenueEligibility review)
    {
        RequireState(
            RevenueState.Calculated,
            RevenueState.Held);

        var reasons = EligibilityHolds(review);

        return Advance(
            reasons.Length == 0
                ? RevenueState.Validated
                : RevenueState.Held,
            review.KnownAt,
            reasons);
    }

    public RevenueLine Hold(
        string reason,
        DateTimeOffset knownAt)
    {
        RequireState(
            RevenueState.Calculated,
            RevenueState.Validated,
            RevenueState.Released,
            RevenueState.Held);

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        return Advance(
            RevenueState.Held, knownAt, new[] { reason });
    }

    public RevenueLine Release(RevenueEligibility review)
    {
        RequireState(
            RevenueState.Validated,
            RevenueState.Held);

        var reasons = EligibilityHolds(review);

        return Advance(
            reasons.Length == 0
                ? RevenueState.Released
                : RevenueState.Held,
            review.KnownAt,
            reasons);
    }

    public RevenueLine Submit(
        RevenueSubmissionRequest request,
        RevenueEligibility review)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireScope(request.Scope);

        // Recording a previously accepted identical submission
        // does not create a second submission.
        if (Submission is { } existing)
        {
            var normalized = request with
            {
                KnownAt = existing.Request.KnownAt,
                IdempotencyKey = existing.Request.IdempotencyKey
            };

            if (normalized == existing.Request)
                return this;

            throw new InvalidOperationException(
                "Conflicting submission retransmission.");
        }

        RequireState(RevenueState.Released);
        RequireIdentity(
            request.SubmissionId, request.IdempotencyKey);

        RequireChronology(request.KnownAt);

        if (request.EffectiveAt > request.KnownAt ||
            request.EffectiveAt < LastKnownAt)
            throw new InvalidOperationException(
                "Invalid submission chronology.");

        var reasons = EligibilityHolds(review).ToList();

        if (review.KnownAt > request.EffectiveAt)
            throw new InvalidOperationException(
                "Submission precedes its eligibility review.");

        if (!request.ApprovalVerified ||
            string.IsNullOrWhiteSpace(request.EvidenceId))
            reasons.Add("submission_approval_missing");

        if (reasons.Count != 0)
            return Advance(
                RevenueState.Held,
                request.KnownAt,
                reasons.ToArray());

        var units = Calculation.Units!.Value;
        var amount = Calculation.Amount!.Value;

        var submission = new RevenueSubmission(
            request,
            units,
            amount,
            checked(review.AvailableUnits - units));

        return Advance(
            RevenueState.Submitted,
            request.KnownAt) with
        {
            Submission = submission
        };
    }

    public RevenuePaymentDecision PostPayment(
        RevenuePaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireScope(request.Scope);

        RequireIdentity(
            request.RemittanceId, request.IdempotencyKey);

        var matching = Payments.Where(p =>
            p.RemittanceId == request.RemittanceId ||
            p.IdempotencyKey == request.IdempotencyKey)
            .ToArray();

        if (matching.Length != 0)
        {
            if (matching.Length == 1)
            {
                var previous = matching[0];

                var normalized = request with
                {
                    KnownAt = previous.KnownAt,
                    IdempotencyKey = previous.IdempotencyKey
                };

                if (normalized == previous)
                    return new(
                        this, PaymentOutcome.Replay, null);
            }

            return new(
                this,
                PaymentOutcome.ReviewRequired,
                "conflicting_payment_retransmission");
        }

        RequireSubmittedClaim();

        RequireChronology(request.KnownAt);

        var submission = Submission!;

        if (request.SubmissionId !=
            submission.Request.SubmissionId)
            return new(
                this, PaymentOutcome.ReviewRequired,
                "payment_submission_mismatch");

        if (!request.EvidenceVerified ||
            string.IsNullOrWhiteSpace(request.EvidenceId))
            return new(
                this, PaymentOutcome.ReviewRequired,
                "payment_evidence_missing");

        if (!ValidMoney(request.Amount) ||
            request.Amount > MaximumMoney - PaidAmount)
            return new(
                this, PaymentOutcome.ReviewRequired,
                "payment_amount_invalid");

        if (request.EffectiveAt <
                submission.Request.EffectiveAt ||
            request.EffectiveAt > request.KnownAt)
            return new(
                this, PaymentOutcome.ReviewRequired,
                "payment_chronology_invalid");

        var next = Advance(
            RevenueState.RemittanceRecorded,
            request.KnownAt) with
        {
            Payments = Array.AsReadOnly(
                Payments.Append(request).ToArray()),
            Resolution = null
        };

        return new(next, PaymentOutcome.Applied, null);
    }

    public RevenueLine Reconcile(DateTimeOffset knownAt)
    {
        RequireState(
            RevenueState.RemittanceRecorded,
            RevenueState.ReconciliationReview);

        if (ReconciliationDifference == 0m)
            return Advance(
                RevenueState.Reconciled, knownAt);

        // A reversal can settle an overpayment. An open difference stays open.
        if (State == RevenueState.ReconciliationReview)
            throw new InvalidOperationException(
                "The payment difference is not resolved.");

        return Advance(
            RevenueState.ReconciliationReview,
            knownAt,
            new[] { "remittance_difference" });
    }

    public RevenueLine CreateCorrection(
        string newId,
        BillingDayCalculation corrected,
        SignedBillingCorrection evidence,
        RecordStamp stamp)
    {
        RequireSubmittedClaim();

        ArgumentException.ThrowIfNullOrWhiteSpace(newId);
        ArgumentNullException.ThrowIfNull(corrected);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(stamp);

        RequireScope(evidence.Scope);
        RequireChronology(stamp.CreatedAt);

        if (newId == Id ||
            !evidence.SignatureVerified ||
            !evidence.SignerAuthorized ||
            string.IsNullOrWhiteSpace(evidence.SignerId) ||
            string.IsNullOrWhiteSpace(evidence.EvidenceId) ||
            evidence.SignedAt > evidence.KnownAt ||
            evidence.KnownAt > corrected.KnownAsOf ||
            corrected.KnownAsOf > stamp.CreatedAt ||
            corrected.KnownAsOf <= Calculation.KnownAsOf ||
            evidence.SignedAt < Calculation.KnownAsOf)
            throw new InvalidOperationException(
                "Correction evidence is invalid.");

        if (corrected.AgencyId != Calculation.AgencyId ||
            corrected.CaseId != Calculation.CaseId ||
            corrected.ChildId != Calculation.ChildId ||
            corrected.LocalDay != Calculation.LocalDay ||
            corrected.Activity != Calculation.Activity ||
            corrected.PolicySnapshot != Calculation.PolicySnapshot ||
            corrected.RateSnapshot != Calculation.RateSnapshot)
            throw new InvalidOperationException(
                "Correction calculation binding mismatch.");

        if (!UsableCalculation(corrected))
            throw new InvalidOperationException(
                "Correction calculation is held or invalid.");

        var originalEvent =
            Calculation.SourceSnapshot.Events.SingleOrDefault(
                e => e.Id == evidence.PreviousEventId);

        var correctedEvent =
            corrected.SourceSnapshot.Events.SingleOrDefault(
                e => e.Id == evidence.CorrectedEventId);

        if (originalEvent is null ||
            correctedEvent is null ||
            correctedEvent.PreviousEventId != originalEvent.Id ||
            !CorrectionEvidenceMatches(correctedEvent, evidence) ||
            correctedEvent.SystemKnownAt > corrected.KnownAsOf ||
            corrected.SourceSnapshot.Events.Any(
                e => e.Id == originalEvent.Id))
            throw new InvalidOperationException(
                "Signed correction lineage is not established.");

        var review = new RevenueCorrectionReview(
            evidence,
            Submission!.Amount,
            Payments.Count == 0 ? null : NetPaidAmount,
            corrected.Amount!.Value);

        // The original line remains unchanged. A separate record
        // contains the corrected calculation and review difference.
        return Create(
            newId, corrected, Binding, Authorization, stamp) with
        {
            State = RevenueState.CorrectionReview,
            PreviousLineId = Id,
            Correction = review,
            HoldReasons = Array.AsReadOnly(
                new[] { "correction_review" })
        };
    }

    private string[] EligibilityHolds(
        RevenueEligibility review)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(review.Authorization);

        RequireScope(review.Scope);
        RequireChronology(review.KnownAt);

        var reasons = new List<string>();

        if (!UsableCalculation(Calculation))
            reasons.Add("calculation_held_or_invalid");

        if (Calculation.Units is not > 0)
            reasons.Add("no_billable_units");

        if (!review.EvidenceVerified ||
            string.IsNullOrWhiteSpace(review.EvidenceId))
            reasons.Add("eligibility_evidence_missing");

        if (review.CheckHolds is null && !review.CredentialsVerified)
            reasons.Add("credential_gap");

        if (!review.DuplicateClear)
            reasons.Add("duplicate_suspicion");

        if (!review.TimingClear)
            reasons.Add("timing_conflict");

        reasons.AddRange(review.AuthorityHolds ?? []);
        reasons.AddRange(review.CheckHolds ?? []);

        var current = review.Authorization;
        var service = Binding.Service;

        if (service.Discipline != Calculation.Activity ||
            service.AuthorizationId != Authorization.Id ||
            Authorization.ServiceId != service.Id ||
            Binding.AuthorizationVersion != Authorization.Version ||
            current.Id != Authorization.Id ||
            current.ServiceId != service.Id ||
            current.Version != Authorization.Version ||
            current.Stamp.AgencyId != Calculation.AgencyId ||
            current.Period != Authorization.Period ||
            !current.Period.Contains(Calculation.LocalDay) ||
            current.Stamp.CreatedAt > review.KnownAt)
            reasons.Add("authorization_mismatch");

        if (review.AvailableUnits < 0 ||
            review.AvailableUnits > current.BalanceUnits ||
            (Calculation.Units is { } units &&
                units > review.AvailableUnits))
            reasons.Add("authorization_balance_insufficient");

        return reasons.ToArray();
    }

    private static bool UsableCalculation(
        BillingDayCalculation calculation) =>
        !calculation.OnHold &&
        calculation.Units is >= 0 &&
        calculation.Amount is { } amount &&
        ValidMoney(amount) &&
        calculation.ComputedMinutes >=
            calculation.CountedMinutes &&
        calculation.CountedMinutes >= 0 &&
        calculation.ComputedMinutes ==
            decimal.Truncate(calculation.ComputedMinutes) &&
        calculation.CountedMinutes ==
            decimal.Truncate(calculation.CountedMinutes) &&
        calculation.ComputedMinutes <= int.MaxValue &&
        (calculation.Units != 0 || amount == 0m);

    private static bool ValidMoney(decimal amount) =>
        amount >= 0 &&
        amount <= MaximumMoney &&
        decimal.Round(amount, 2) == amount;

    private static void RequireIdentity(
        string identity,
        string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (key.Length > 200)
            throw new ArgumentException(
                "Idempotency key is too long.");
    }

    private void RequireScope(RevenueScope scope)
    {
        if (scope != Scope)
            throw new ArgumentException(
                "Revenue operation scope mismatch.");
    }

    private void RequireChronology(DateTimeOffset knownAt)
    {
        if (knownAt < LastKnownAt)
            throw new InvalidOperationException(
                "Revenue operation precedes known state.");
    }

    private void RequireState(params RevenueState[] allowed)
    {
        if (!allowed.Contains(State))
            throw new InvalidOperationException(
                $"Operation not permitted from {State}.");
    }

    private RevenueLine Advance(
        RevenueState state,
        DateTimeOffset knownAt,
        params string[] reasons)
    {
        RequireChronology(knownAt);

        return this with
        {
            State = state,
            Revision = checked(Revision + 1),
            LastKnownAt = knownAt.ToUniversalTime(),
            HoldReasons = Array.AsReadOnly(
                reasons.Distinct(StringComparer.Ordinal)
                    .ToArray())
        };
    }
}
