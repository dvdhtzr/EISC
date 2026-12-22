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

    [Fact]
    public void Deadline_has_not_elapsed_on_its_due_date()
    {
        ReferralExceptionAttention On(DateOnly day) =>
            ReferralExceptionRules.Evaluate(
                "case", Clock, day, KnownAt, null, null);

        Assert.False(On(Clock.Due).OriginalDeadlineElapsed);
        Assert.True(On(Clock.Due.AddDays(1)).OriginalDeadlineElapsed);
    }

    [Fact]
    public void Report_requires_case_revision_reporter_and_source()
    {
        Assert.Throws<ArgumentException>(() =>
            ReferralExceptionRules.Evaluate(
                " ", Clock, Today, KnownAt, null, null));
        Assert.Throws<ArgumentNullException>(() =>
            ReferralExceptionRules.Evaluate(
                "case", null!, Today, KnownAt, null, null));

        foreach (var invalid in new[]
        {
            Report() with { CaseId = "other" },
            Report() with { RevisionId = " " },
            Report() with { ReporterId = " " },
            Report() with { SourceEvidenceId = " " }
        })
            Assert.Throws<ArgumentException>(() => Evaluate(invalid));

        Assert.Throws<ArgumentNullException>(() =>
            Evaluate(Report() with { Efforts = null! }));
    }

    [Fact]
    public void Barrier_dates_are_bounded_by_referral_and_today()
    {
        var cleared = Report() with
        {
            ClearedOn = Today,
            ClearanceEvidenceId = "clearance"
        };

        foreach (var valid in new[]
        {
            Report() with { BeganOn = Referral },
            Report() with { BeganOn = Today },
            cleared,
            cleared with { ClearedOn = cleared.BeganOn }
        })
            Assert.Equal("independent_exception_review_required",
                Evaluate(valid).Status);

        foreach (var invalid in new[]
        {
            Report() with { BeganOn = Referral.AddDays(-1) },
            Report() with { BeganOn = Today.AddDays(1) },
            cleared with { ClearedOn = cleared.BeganOn.AddDays(-1) },
            cleared with { ClearedOn = Today.AddDays(1) },
            Report() with { ClearanceEvidenceId = "clearance" }
        })
            Assert.Throws<ArgumentException>(() => Evaluate(invalid));
    }

    [Fact]
    public void Consent_efforts_are_bounded_by_the_report()
    {
        var report = Report() with
        {
            ClearedOn = Today.AddDays(-2),
            ClearanceEvidenceId = "clearance"
        };

        ReferralExceptionAttention With(ReferralConsentEffort effort) =>
            Evaluate(report with { Efforts = [effort] }, Review());

        foreach (var valid in new[]
        {
            Effort("a") with { OccurredOn = Referral },
            Effort("a") with { OccurredOn = Today.AddDays(-2) },
            Effort("a") with { RecordedAt = report.RecordedAt }
        })
            Assert.Equal("reviewed_barrier_cleared", With(valid).Status);

        foreach (var invalid in new[]
        {
            Effort(" "),
            Effort("a") with { OccurredOn = Referral.AddDays(-1) },
            Effort("a") with { OccurredOn = Today.AddDays(-1) },
            Effort("a") with { RecordedAt = report.RecordedAt.AddTicks(1) }
        })
            Assert.Throws<ArgumentException>(() => With(invalid));

        Assert.Throws<ArgumentException>(() => Evaluate(Report() with
        {
            Efforts = [Effort("a") with { OccurredOn = Today.AddDays(1) }]
        }));
    }

    [Fact]
    public void Incomplete_or_premature_review_does_not_verify()
    {
        foreach (var invalid in new[]
        {
            Review() with { ReviewerId = " " },
            Review() with { FindingEvidenceId = " " },
            Review() with { RecordedAt = Report().RecordedAt.AddTicks(-1) },
            Review("unrecognized")
        })
        {
            var result = Evaluate(Report(), invalid);
            Assert.Equal("independent_exception_review_required", result.Status);
            Assert.True(result.InterimPlanConsiderationRequired);
        }

        Assert.Equal("reviewed_barrier_reported", Evaluate(
            Report(),
            Review() with { RecordedAt = Report().RecordedAt }).Status);
    }

    [Fact]
    public void Ordinary_delay_still_reports_recorded_clearance()
    {
        var report = Report("staffing_shortage");
        Assert.False(Evaluate(report).ResumeActionRequired);
        Assert.False(Evaluate(report).InterimPlanConsiderationRequired);
        Assert.True(Evaluate(report with
        {
            ClearedOn = Today,
            ClearanceEvidenceId = "clearance"
        }).ResumeActionRequired);
    }
}
