namespace EI.Rules;

// Pure projection of evidence supplied by a future scoped repository.
// No authority, signature, deadline extension or task closure is granted here.
public sealed record ReferralConsentEffort(
    string CaseId, string EvidenceId, DateOnly OccurredOn,
    DateTimeOffset RecordedAt, bool Unsuccessful);

public sealed record ReferralExceptionReport(
    string CaseId, string RevisionId, string ReporterId,
    string Reason, string SourceEvidenceId, DateOnly BeganOn,
    DateOnly? ClearedOn, string? ClearanceEvidenceId,
    DateTimeOffset RecordedAt, ReferralConsentEffort[] Efforts);

public sealed record ReferralExceptionReview(
    string CaseId, string ReportRevisionId, string ReviewerId,
    string FindingEvidenceId, DateTimeOffset RecordedAt, string Decision);

public sealed record ReferralExceptionAttention(
    DeadlineResult OriginalDeadline, bool OriginalDeadlineElapsed,
    string Status, bool ResumeActionRequired, bool InterimPlanConsiderationRequired);

public static class ReferralExceptionRules
{
    public static ReferralExceptionAttention Evaluate(
        string caseId, DeadlineResult original, DateOnly today,
        DateTimeOffset knownAt, ReferralExceptionReport? report,
        ReferralExceptionReview? review)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        ArgumentNullException.ThrowIfNull(original);
        if (original.Activity != "referral_day_45")
            throw new ArgumentException("Day-45 clock required.", nameof(original));

        ReferralExceptionAttention Result(string status, bool resume = false,
            bool considerInterim = false) =>
            new(original, today > original.Due, status, resume, considerInterim);

        if (report is null)
            return Result("no_exception_report");
        if (report.CaseId != caseId)
            throw new ArgumentException("Report case mismatch.", nameof(report));
        if (report.RecordedAt > knownAt)
            return Result("no_exception_report");

        ArgumentException.ThrowIfNullOrWhiteSpace(report.RevisionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(report.ReporterId);
        ArgumentException.ThrowIfNullOrWhiteSpace(report.SourceEvidenceId);
        ArgumentNullException.ThrowIfNull(report.Efforts);

        if (report.BeganOn < original.Anchor || report.BeganOn > today ||
            report.ClearedOn < report.BeganOn || report.ClearedOn > today ||
            (report.ClearedOn is not null) !=
                !string.IsNullOrWhiteSpace(report.ClearanceEvidenceId))
            throw new ArgumentException("Invalid barrier or clearance evidence.", nameof(report));

        // A recorded clearance is actionable even before independent review.
        // Do not make resuming work contingent on approving an exception.
        bool cleared = report.ClearedOn is not null;
        if (report.Reason is not ("exceptional_family_circumstances" or
            "consent_unavailable_after_efforts"))
            return Result("ordinary_delay_no_exception", cleared);

        foreach (var effort in report.Efforts)
        {
            if (effort.CaseId != caseId ||
                string.IsNullOrWhiteSpace(effort.EvidenceId) ||
                effort.RecordedAt > report.RecordedAt ||
                effort.OccurredOn < original.Anchor ||
                effort.OccurredOn > today ||
                (report.ClearedOn is DateOnly end && effort.OccurredOn > end))
                throw new ArgumentException("Invalid consent effort evidence.", nameof(report));
        }

        if (report.Efforts.Select(e => e.EvidenceId)
            .Distinct(StringComparer.Ordinal).Count() != report.Efforts.Length)
            throw new ArgumentException("Duplicate consent effort evidence.", nameof(report));

        if (report.Reason == "consent_unavailable_after_efforts" &&
            report.Efforts.Count(e => e.Unsuccessful) < 2)
            return Result("repeated_unsuccessful_efforts_not_established", cleared);

        // This is an evidence-readiness indicator only. A scoped repository must
        // resolve the current immutable revision and live independent authority.
        if (review is null || review.RecordedAt > knownAt ||
            review.CaseId != caseId || review.ReportRevisionId != report.RevisionId ||
            review.RecordedAt < report.RecordedAt ||
            string.IsNullOrWhiteSpace(review.ReviewerId) ||
            review.ReviewerId == report.ReporterId ||
            string.IsNullOrWhiteSpace(review.FindingEvidenceId))
            return Result("independent_exception_review_required", cleared, true);

        return review.Decision switch
        {
            "rejected" => Result("exception_evidence_rejected", cleared, true),
            "verified" => Result(cleared ? "reviewed_barrier_cleared" :
                "reviewed_barrier_reported", cleared, true),
            _ => Result("independent_exception_review_required", cleared, true)
        };
    }
}
