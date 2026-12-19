using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5ReferralExceptionRuleTests
{
    private static readonly DateOnly Referral = new(2026, 9, 1);
    private static readonly DateOnly Today = new(2026, 10, 20);
    private static readonly DateTimeOffset KnownAt = new(2026, 10, 20, 16, 0, 0, TimeSpan.Zero);
    private static readonly DeadlineResult Clock = new(
        "referral_day_45", Referral, Referral.AddDays(44), "policy", 1, "source", "section");

    private static ReferralExceptionReport Report(string reason = "exceptional_family_circumstances") =>
        new("case", "revision", "reporter", reason, "evidence", Referral.AddDays(5),
            null, null, KnownAt.AddDays(-1), []);

    private static ReferralExceptionReview Review(string decision = "verified") =>
        new("case", "revision", "reviewer", "finding", KnownAt, decision);

    private static ReferralExceptionAttention Evaluate(
        ReferralExceptionReport? report, ReferralExceptionReview? review = null) =>
        ReferralExceptionRules.Evaluate("case", Clock, Today, KnownAt, report, review);

    private static ReferralConsentEffort Effort(string id, bool unsuccessful = true) =>
        new("case", id, Referral.AddDays(6), KnownAt.AddDays(-2), unsuccessful);

    [Fact]
    public void No_report_retains_original_clock()
    {
        var result = Evaluate(null);
        Assert.Equal(Clock, result.OriginalDeadline);
        Assert.True(result.OriginalDeadlineElapsed);
        Assert.Equal("no_exception_report", result.Status);
    }

    [Theory]
    [InlineData("staffing_shortage")]
    [InlineData("assignment_delay")]
    [InlineData("unknown")]
    public void Ordinary_delay_never_becomes_exception(string reason)
    {
        var result = Evaluate(Report(reason), Review());
        Assert.Equal("ordinary_delay_no_exception", result.Status);
        Assert.Equal(Clock, result.OriginalDeadline);
        Assert.True(result.OriginalDeadlineElapsed);
    }

    [Fact]
    public void Independent_review_does_not_extend_deadline()
    {
        var result = Evaluate(Report(), Review());
        Assert.Equal("reviewed_barrier_reported", result.Status);
        Assert.Equal(Clock, result.OriginalDeadline);
        Assert.True(result.OriginalDeadlineElapsed);
        Assert.True(result.InterimPlanConsiderationRequired);
        Assert.False(result.ResumeActionRequired);
    }

    [Fact]
    public void Missing_rejected_and_self_review_fail_closed()
    {
        Assert.Equal("independent_exception_review_required", Evaluate(Report()).Status);
        Assert.Equal("independent_exception_review_required",
            Evaluate(Report(), Review() with { ReviewerId = "reporter" }).Status);
        Assert.Equal("exception_evidence_rejected",
            Evaluate(Report(), Review("rejected")).Status);
    }

    [Fact]
    public void Superseded_review_does_not_verify_new_revision()
    {
        Assert.Equal("independent_exception_review_required",
            Evaluate(Report() with { RevisionId = "successor" }, Review()).Status);
    }

    [Fact]
    public void Later_known_report_or_review_is_not_retroactive()
    {
        Assert.Equal("no_exception_report",
            Evaluate(Report() with { RecordedAt = KnownAt.AddMinutes(1) }, Review()).Status);
        Assert.Equal("independent_exception_review_required",
            Evaluate(Report(), Review() with { RecordedAt = KnownAt.AddMinutes(1) }).Status);
    }

    [Fact]
    public void Repeated_efforts_need_distinct_unsuccessful_evidence()
    {
        var report = Report("consent_unavailable_after_efforts");
        Assert.Equal("repeated_unsuccessful_efforts_not_established",
            Evaluate(report with { Efforts = [Effort("a"), Effort("b", false)] }, Review()).Status);
        Assert.Throws<ArgumentException>(() =>
            Evaluate(report with { Efforts = [Effort("a"), Effort("a")] }, Review()));
        Assert.Equal("reviewed_barrier_reported",
            Evaluate(report with { Efforts = [Effort("a"), Effort("b")] }, Review()).Status);
    }

    [Fact]
    public void Cross_case_evidence_is_not_combined()
    {
        var report = Report("consent_unavailable_after_efforts");
        Assert.Throws<ArgumentException>(() =>
            Evaluate(report with { Efforts = [Effort("a"), Effort("b") with { CaseId = "other" }] }));
        Assert.Equal("independent_exception_review_required",
            Evaluate(Report(), Review() with { CaseId = "other" }).Status);
    }

    [Fact]
    public void Recorded_clearance_routes_resume_even_without_review()
    {
        var cleared = Report() with
        {
            ClearedOn = Today.AddDays(-2),
            ClearanceEvidenceId = "clearance"
        };
        Assert.True(Evaluate(cleared).ResumeActionRequired);
        Assert.True(Evaluate(cleared, Review("rejected")).ResumeActionRequired);
        var reviewed = Evaluate(cleared, Review());
        Assert.Equal("reviewed_barrier_cleared", reviewed.Status);
        Assert.True(reviewed.ResumeActionRequired);
        Assert.Equal(Clock, reviewed.OriginalDeadline);
    }

    [Fact]
    public void Clearance_without_evidence_is_invalid()
    {
        Assert.Throws<ArgumentException>(() =>
            Evaluate(Report() with { ClearedOn = Today }));
    }

    [Fact]
    public void Another_clock_cannot_be_reinterpreted()
    {
        Assert.Throws<ArgumentException>(() => ReferralExceptionRules.Evaluate(
            "case", Clock with { Activity = "mde_packet" }, Today, KnownAt, Report(), Review()));
    }
}
