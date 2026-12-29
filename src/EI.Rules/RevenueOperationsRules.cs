namespace EI.Rules;

public enum RevenueActivity
{
    Coordination,
    Evaluation,
    DirectService
}

public enum RevenueUnitBasis
{
    CoordinationMinutes,
    EvaluationUnit,
    DirectServiceMinutes
}

public enum RevenueClaimStatus
{
    Received,
    Rejected,
    Accepted,
    Denied,
    Partial,
    Paid,
    Reversed,
    CorrectionReview,
    IssueReview,
    Closed
}

public enum RevenueTransferStatus
{
    Prepared,
    Sent,
    Received,
    Rejected,
    Uncertain,
    ReconciliationRequired
}

public sealed record RevenueRateModifier(
    string Code,
    decimal Multiplier,
    bool Verified);

public sealed record RevenueRateEvidence(
    string PolicyId,
    int PolicyVersion,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Currency,
    decimal AmountPerUnit,
    bool Verified,
    string EvidenceId);

public sealed record RevenueEligibilityEvidence(
    bool EligibilityVerified,
    bool SignatureVerified,
    bool CredentialsVerified,
    bool OrderVerified,
    bool AuthorizationVerified,
    bool ServiceDateVerified,
    bool DuplicateClear,
    bool IntervalClear,
    bool TimelyFiling,
    bool ExceptionReviewCompleted,
    string EvidenceId);

public sealed record RevenueClaimInput(
    string AgencyId,
    string CaseId,
    string ServiceId,
    string ClaimId,
    RevenueActivity Activity,
    RevenueUnitBasis UnitBasis,
    DateOnly ServiceDate,
    int Units,
    RevenueRateEvidence Rate,
    IReadOnlyList<RevenueRateModifier> Modifiers,
    RevenueEligibilityEvidence Evidence,
    DateTimeOffset KnownAt)
{
    public RevenueClaimInput(
        string agencyId,
        string caseId,
        string serviceId,
        string claimId,
        RevenueActivity activity,
        RevenueUnitBasis unitBasis,
        DateOnly serviceDate,
        int units,
        RevenueRateEvidence rate,
        IEnumerable<RevenueRateModifier> modifiers,
        RevenueEligibilityEvidence evidence,
        DateTimeOffset knownAt)
        : this(
            Required(agencyId, nameof(agencyId)),
            Required(caseId, nameof(caseId)),
            Required(serviceId, nameof(serviceId)),
            Required(claimId, nameof(claimId)),
            activity,
            unitBasis,
            serviceDate,
            units,
            rate ?? throw new ArgumentNullException(nameof(rate)),
            FreezeModifiers(modifiers),
            evidence ?? throw new ArgumentNullException(nameof(evidence)),
            knownAt.ToUniversalTime())
    {
    }

    private static string Required(string value, string parameter) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("A nonblank value is required.", parameter)
            : value;

    private static IReadOnlyList<RevenueRateModifier> FreezeModifiers(
        IEnumerable<RevenueRateModifier> modifiers)
    {
        ArgumentNullException.ThrowIfNull(modifiers);
        var values = modifiers.ToArray();
        if (values.Any(x => x is null) ||
            values.Any(x => string.IsNullOrWhiteSpace(x.Code)) ||
            values.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new ArgumentException("Modifiers must have unique nonblank codes.", nameof(modifiers));
        return Array.AsReadOnly(values);
    }
}

public sealed record RevenueClaimDecision(
    RevenueClaim Claim,
    IReadOnlyList<string> Reasons);

public sealed record RevenueClaim
{
    private const decimal MaximumMoney = 9999999999999999.99m;

    private RevenueClaim() { }

    public string AgencyId { get; private init; } = "";
    public string CaseId { get; private init; } = "";
    public string ServiceId { get; private init; } = "";
    public string ClaimId { get; private init; } = "";
    public RevenueActivity Activity { get; private init; }
    public RevenueUnitBasis UnitBasis { get; private init; }
    public DateOnly ServiceDate { get; private init; }
    public int Units { get; private init; }
    public decimal CalculatedAmount { get; private init; }
    public RevenueRateEvidence Rate { get; private init; } = null!;
    public IReadOnlyList<RevenueRateModifier> Modifiers { get; private init; } = [];
    public RevenueEligibilityEvidence Evidence { get; private init; } = null!;
    public RevenueClaimStatus Status { get; private init; }
    public IReadOnlyList<string> Reasons { get; private init; } = [];
    public string? SubmissionId { get; private init; }
    public string? RemittanceId { get; private init; }
    public decimal? RemittedAmount { get; private init; }
    public string? PreviousClaimId { get; private init; }
    public decimal? OriginalCalculatedAmount { get; private init; }
    public string? CorrectionEvidenceId { get; private init; }
    public bool AdjustmentReconciled { get; private init; }
    public DateTimeOffset KnownAt { get; private init; }

    public static RevenueClaimDecision Receive(RevenueClaimInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var reasons = Validate(input).ToArray();
        var amount = CalculateAmount(input);
        var status = reasons.Length == 0
            ? RevenueClaimStatus.Received
            : RevenueClaimStatus.IssueReview;

        return new(
            new RevenueClaim
            {
                AgencyId = input.AgencyId,
                CaseId = input.CaseId,
                ServiceId = input.ServiceId,
                ClaimId = input.ClaimId,
                Activity = input.Activity,
                UnitBasis = input.UnitBasis,
                ServiceDate = input.ServiceDate,
                Units = input.Units,
                CalculatedAmount = amount,
                Rate = input.Rate,
                Modifiers = input.Modifiers,
                Evidence = input.Evidence,
                Status = status,
                Reasons = Array.AsReadOnly(reasons),
                KnownAt = input.KnownAt
            },
            Array.AsReadOnly(reasons));
    }

    public RevenueClaimDecision Review()
    {
        RequireState(RevenueClaimStatus.Received, RevenueClaimStatus.IssueReview);
        var reasons = Reasons
            .Concat(ValidateEvidence(Evidence))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return Advance(
            reasons.Length == 0 ? RevenueClaimStatus.Accepted : RevenueClaimStatus.Rejected,
            reasons);
    }

    public RevenueClaim Submit(string submissionId, DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.Accepted);
        RequireIdentity(submissionId);
        RequireChronology(knownAt);
        return this with { SubmissionId = submissionId, KnownAt = knownAt.ToUniversalTime() };
    }

    public RevenueClaim RecordResponse(
        RevenueClaimStatus response,
        string reason,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.Accepted);
        if (response is not (RevenueClaimStatus.Accepted or RevenueClaimStatus.Denied or RevenueClaimStatus.Rejected))
            throw new ArgumentException("Claim response must be accepted, rejected or denied.", nameof(response));
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A response reason is required.", nameof(reason));
        RequireChronology(knownAt);
        return this with
        {
            Status = response,
            Reasons = [reason],
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    public RevenueClaim RecordRemittance(
        string remittanceId,
        decimal amount,
        string evidenceId,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.Accepted);
        RequireIdentity(remittanceId);
        RequireIdentity(evidenceId);
        RequireChronology(knownAt);
        if (SubmissionId is null)
            throw new InvalidOperationException("Remittance requires a recorded submission.");
        if (!ValidMoney(amount) || amount > CalculatedAmount)
            throw new InvalidOperationException("Remittance amount is invalid.");

        var status = amount == CalculatedAmount
            ? RevenueClaimStatus.Paid
            : RevenueClaimStatus.Partial;
        return this with
        {
            Status = status,
            RemittanceId = remittanceId,
            RemittedAmount = amount,
            Reasons = amount == CalculatedAmount ? [] : ["partial_remittance"],
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    public RevenueClaim MarkUnmatchedRemittance(
        string remittanceId,
        string reason,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.Accepted);
        RequireIdentity(remittanceId);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("An unmatched remittance reason is required.", nameof(reason));
        RequireChronology(knownAt);
        return this with
        {
            Status = RevenueClaimStatus.IssueReview,
            RemittanceId = remittanceId,
            Reasons = ["unmatched_remittance", reason],
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    public RevenueClaim Reverse(
        string evidenceId,
        string reason,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.Paid, RevenueClaimStatus.Partial);
        RequireIdentity(evidenceId);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reversal reason is required.", nameof(reason));
        RequireChronology(knownAt);
        return this with
        {
            Status = RevenueClaimStatus.Reversed,
            Reasons = [reason],
            CorrectionEvidenceId = evidenceId,
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    public RevenueClaim CreateCorrection(
        string correctionClaimId,
        decimal correctedAmount,
        string evidenceId,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.Paid, RevenueClaimStatus.Partial, RevenueClaimStatus.Reversed);
        RequireIdentity(correctionClaimId);
        RequireIdentity(evidenceId);
        RequireChronology(knownAt);
        if (correctionClaimId == ClaimId || !ValidMoney(correctedAmount) || correctedAmount > CalculatedAmount)
            throw new InvalidOperationException("Corrected amount is invalid.");
        return this with
        {
            ClaimId = correctionClaimId,
            PreviousClaimId = ClaimId,
            OriginalCalculatedAmount = CalculatedAmount,
            Status = RevenueClaimStatus.CorrectionReview,
            CalculatedAmount = correctedAmount,
            CorrectionEvidenceId = evidenceId,
            Reasons = ["correction_review"],
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    public RevenueClaim CloseIssue(
        string reconciliationEvidenceId,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.IssueReview, RevenueClaimStatus.CorrectionReview, RevenueClaimStatus.Partial);
        RequireIdentity(reconciliationEvidenceId);
        if (!AdjustmentReconciled && Status is RevenueClaimStatus.CorrectionReview or RevenueClaimStatus.Partial)
            throw new InvalidOperationException("Adjustment reconciliation is required before issue closure.");
        RequireChronology(knownAt);
        return this with
        {
            Status = RevenueClaimStatus.Closed,
            AdjustmentReconciled = true,
            Reasons = [],
            CorrectionEvidenceId = reconciliationEvidenceId,
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    public RevenueClaim ReconcileAdjustment(
        string evidenceId,
        DateTimeOffset knownAt)
    {
        RequireState(RevenueClaimStatus.IssueReview, RevenueClaimStatus.CorrectionReview, RevenueClaimStatus.Partial);
        RequireIdentity(evidenceId);
        RequireChronology(knownAt);
        return this with
        {
            AdjustmentReconciled = true,
            CorrectionEvidenceId = evidenceId,
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    private RevenueClaimDecision Advance(RevenueClaimStatus status, IReadOnlyList<string> reasons) =>
        new(this with
        {
            Status = status,
            Reasons = reasons,
            KnownAt = KnownAt
        }, reasons);

    private void RequireState(params RevenueClaimStatus[] allowed)
    {
        if (!allowed.Contains(Status))
            throw new InvalidOperationException($"Claim state {Status} does not allow this operation.");
    }

    private void RequireChronology(DateTimeOffset knownAt)
    {
        if (knownAt < KnownAt)
            throw new InvalidOperationException("Revenue operation moves backward in known time.");
    }

    private static void RequireIdentity(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("A nonblank identity is required.");
    }

    private static IEnumerable<string> Validate(RevenueClaimInput input)
    {
        if (input.Units <= 0)
            yield return "no_billable_units";
        if (input.Rate.EffectiveFrom > input.ServiceDate || input.Rate.EffectiveTo < input.ServiceDate)
            yield return "rate_not_effective_on_service_date";
        if (!input.Rate.Verified || string.IsNullOrWhiteSpace(input.Rate.EvidenceId))
            yield return "rate_evidence_missing";
        if (input.Activity == RevenueActivity.Evaluation && input.UnitBasis != RevenueUnitBasis.EvaluationUnit)
            yield return "evaluation_cannot_use_sc_minutes";
        if (input.Activity == RevenueActivity.Coordination && input.UnitBasis != RevenueUnitBasis.CoordinationMinutes)
            yield return "coordination_requires_coordination_minutes";
        if (input.Activity == RevenueActivity.DirectService && input.UnitBasis != RevenueUnitBasis.DirectServiceMinutes)
            yield return "direct_service_requires_direct_service_minutes";
        if (input.Rate.Currency != "USD" || !ValidMoney(input.Rate.AmountPerUnit))
            yield return "unsupported_or_invalid_rate";
        foreach (var modifier in input.Modifiers)
        {
            if (!modifier.Verified || modifier.Multiplier <= 0 || modifier.Multiplier > 10 ||
                decimal.Round(modifier.Multiplier, 4) != modifier.Multiplier)
                yield return "unsupported_or_unverified_modifier";
        }
        foreach (var reason in ValidateEvidence(input.Evidence))
            yield return reason;
    }

    private static IEnumerable<string> ValidateEvidence(RevenueEligibilityEvidence evidence)
    {
        if (!evidence.EligibilityVerified) yield return "eligibility_evidence_missing";
        if (!evidence.SignatureVerified) yield return "signature_evidence_missing";
        if (!evidence.CredentialsVerified) yield return "credential_gap";
        if (!evidence.OrderVerified) yield return "order_evidence_missing";
        if (!evidence.AuthorizationVerified) yield return "authorization_evidence_missing";
        if (!evidence.ServiceDateVerified) yield return "service_date_unverified";
        if (!evidence.DuplicateClear) yield return "duplicate_suspicion";
        if (!evidence.IntervalClear) yield return "interval_conflict";
        if (!evidence.TimelyFiling && !evidence.ExceptionReviewCompleted)
            yield return "timely_filing_exception_review_required";
        if (string.IsNullOrWhiteSpace(evidence.EvidenceId)) yield return "claim_evidence_missing";
    }

    private static decimal CalculateAmount(RevenueClaimInput input)
    {
        var multiplier = input.Modifiers.Aggregate(1m, (current, modifier) => current * modifier.Multiplier);
        var amount = input.Units * input.Rate.AmountPerUnit * multiplier;
        if (!ValidMoney(amount))
            throw new InvalidOperationException("Calculated claim amount is invalid.");
        return decimal.Round(amount, 2, MidpointRounding.ToEven);
    }

    private static bool ValidMoney(decimal amount) =>
        amount >= 0 && amount <= MaximumMoney && decimal.Round(amount, 2) == amount;
}

public sealed record RevenueTransfer(
    string AgencyId,
    string CaseId,
    string ClaimId,
    string ContentVersion,
    string DestinationReference,
    string AttemptId,
    RevenueTransferStatus Status,
    string? ReceiptReference,
    string? Reason,
    DateTimeOffset KnownAt)
{
    public static RevenueTransfer Prepare(
        string agencyId,
        string caseId,
        string claimId,
        string contentVersion,
        string destinationReference,
        string attemptId,
        DateTimeOffset knownAt)
    {
        foreach (var value in new[] { agencyId, caseId, claimId, contentVersion, destinationReference, attemptId })
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Transfer identity is required.");
        return new(agencyId, caseId, claimId, contentVersion, destinationReference, attemptId,
            RevenueTransferStatus.Prepared, null, null, knownAt.ToUniversalTime());
    }

    public RevenueTransfer Sent(DateTimeOffset knownAt) =>
        Advance(RevenueTransferStatus.Sent, null, null, knownAt);

    public RevenueTransfer Acknowledge(string receiptReference, DateTimeOffset knownAt) =>
        Advance(RevenueTransferStatus.Received, Required(receiptReference), null, knownAt);

    public RevenueTransfer Reject(string reason, DateTimeOffset knownAt) =>
        Advance(RevenueTransferStatus.Rejected, null, Required(reason), knownAt);

    public RevenueTransfer MarkUncertain(string reason, DateTimeOffset knownAt) =>
        Advance(RevenueTransferStatus.ReconciliationRequired, null, Required(reason), knownAt);

    public RevenueTransfer Reconcile(string receiptReference, DateTimeOffset knownAt)
    {
        if (Status != RevenueTransferStatus.ReconciliationRequired)
            throw new InvalidOperationException("Only uncertain transfers require reconciliation.");
        return Advance(RevenueTransferStatus.Received, Required(receiptReference), null, knownAt);
    }

    // The destination confirmed that an uncertain attempt never arrived, so a
    // new attempt cannot create a second claim.
    public RevenueTransfer ConfirmNotReceived(string reason, DateTimeOffset knownAt)
    {
        if (Status != RevenueTransferStatus.ReconciliationRequired)
            throw new InvalidOperationException("Only uncertain transfers can be confirmed as not received.");
        if (knownAt < KnownAt) throw new InvalidOperationException("Transfer moves backward in known time.");
        return this with
        {
            Status = RevenueTransferStatus.Rejected,
            Reason = Required(reason),
            KnownAt = knownAt.ToUniversalTime()
        };
    }

    private RevenueTransfer Advance(RevenueTransferStatus status, string? receipt, string? reason, DateTimeOffset knownAt)
    {
        if (knownAt < KnownAt) throw new InvalidOperationException("Transfer moves backward in known time.");
        if (Status is RevenueTransferStatus.Received or RevenueTransferStatus.Rejected)
            throw new InvalidOperationException("Terminal transfer outcome cannot be overwritten.");
        if (status == RevenueTransferStatus.Sent && Status != RevenueTransferStatus.Prepared)
            throw new InvalidOperationException("Only a prepared transfer can be sent.");
        if (status is RevenueTransferStatus.Received or RevenueTransferStatus.Rejected or RevenueTransferStatus.ReconciliationRequired)
            if (Status != RevenueTransferStatus.Sent &&
                !(status == RevenueTransferStatus.Received && Status == RevenueTransferStatus.ReconciliationRequired))
                throw new InvalidOperationException("Transfer must be sent before an external outcome is recorded.");
        return this with { Status = status, ReceiptReference = receipt, Reason = reason, KnownAt = knownAt.ToUniversalTime() };
    }

    private static string Required(string value) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("A nonblank transfer value is required.") : value;
}
