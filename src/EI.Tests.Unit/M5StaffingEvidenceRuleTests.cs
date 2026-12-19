using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingEvidenceRuleTests
{
    private static readonly DateOnly Date=new(2026,10,12);

    private static readonly DateTimeOffset Now=
        new(2026,12,14,20,0,0,TimeSpan.Zero);

    private static StaffingTimingAnchors Anchors() =>
        new(Date,Date,Date,null,null,"ordinary");

    private static StaffingTimingCalculation Calculation() =>
        new(null,null,Date.AddDays(14),Date,
            ["independent_timing_evidence_review_required"]);

    private static StaffingEvidenceFinding Finding(
        string kind,string status="verified",
        int version=1,string target="REPORT") =>
        new(target,kind,version,status,
            kind+"-"+version,Now);

    private static StaffingEvidenceFinding[] Complete() =>
        StaffingEvidenceRules.RequiredTimingKinds(Anchors())
            .Select(kind=>Finding(kind)).ToArray();

    [Fact]
    public void Reported_dates_alone_are_not_verified()
    {
        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors(),Calculation(),false,[]);

        Assert.False(result.AllRequiredEvidenceReviewed);
        Assert.Null(result.EvidenceReviewedOrdinaryDate);
        Assert.Equal(4,result.OutstandingKinds.Length);
    }

    [Fact]
    public void Complete_independent_reviews_preserve_ordinary_date()
    {
        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors(),Calculation(),false,Complete());

        Assert.Equal("ordinary_evidence_reviewed",result.Status);
        Assert.True(result.AllRequiredEvidenceReviewed);
        Assert.Equal(Date.AddDays(14),
            result.EvidenceReviewedOrdinaryDate);
    }

    [Fact]
    public void Different_report_cannot_supply_review()
    {
        var unrelated=Complete().Select(item=>
            item with { TargetEventId="OTHER" });

        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors(),Calculation(),false,unrelated);

        Assert.Equal(4,result.OutstandingKinds.Length);
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("review_required")]
    public void Latest_adverse_review_blocks_prior_verification(
        string status)
    {
        var reviews=Complete().Append(
            Finding("written_consent",status,2));

        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors(),Calculation(),false,reviews);

        Assert.False(result.AllRequiredEvidenceReviewed);
        Assert.Contains("written_consent",result.OutstandingKinds);
    }

    [Fact]
    public void Corrected_report_source_blocks_reviewed_date()
    {
        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors(),Calculation(),true,Complete());

        Assert.Equal("source_review_required",result.Status);
        Assert.Null(result.EvidenceReviewedOrdinaryDate);
    }

    [Fact]
    public void Reviewed_device_evidence_is_not_exception_approval()
    {
        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors() with { DeviceApplicability="device" },
            Calculation(),false,Complete());

        Assert.True(result.AllRequiredEvidenceReviewed);
        Assert.Equal("exception_policy_review_required",result.Status);
        Assert.Null(result.EvidenceReviewedOrdinaryDate);
    }

    [Fact]
    public void Later_projection_requires_separate_review()
    {
        var anchors=Anchors() with {
            LaterProjectionOn=Date.AddDays(20),
            LaterProjectionReference="REPORTED-APPROVAL"
        };

        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",anchors,Calculation(),false,Complete());

        Assert.Contains("later_projection",result.OutstandingKinds);

        result=StaffingEvidenceRules.AssessTiming(
            "REPORT",anchors,Calculation(),false,
            Complete().Append(Finding("later_projection")));

        Assert.Equal("exception_policy_review_required",result.Status);
        Assert.Null(result.EvidenceReviewedOrdinaryDate);
    }

    [Fact]
    public void Conflicting_anchors_remain_under_review()
    {
        var calculation=Calculation() with {
            ReviewReasons=[
                "independent_timing_evidence_review_required",
                "signature_and_consent_dates_differ"
            ]
        };

        var result=StaffingEvidenceRules.AssessTiming(
            "REPORT",Anchors(),calculation,false,Complete());

        Assert.Equal(
            "timing_conflict_or_policy_review_required",
            result.Status);
    }

    [Fact]
    public void Delivery_review_is_bound_to_exact_report()
    {
        Assert.False(StaffingEvidenceRules.ReviewedDelivery(
            "REPORT",[Finding("delivery",target:"OTHER")]));

        Assert.True(StaffingEvidenceRules.ReviewedDelivery(
            "REPORT",[Finding("delivery")]));

        Assert.False(StaffingEvidenceRules.ReviewedDelivery(
            "REPORT",[
                Finding("delivery"),
                Finding("delivery","review_required",2)
            ]));
    }
}
