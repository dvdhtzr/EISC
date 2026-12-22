using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingTimingRuleTests
{
    private static readonly DateOnly Anchor=new(2026,10,12);
    private static readonly DateOnly Today=new(2026,12,14);

    private static StaffingTimingAnchors Anchors() =>
        new(Anchor,Anchor,Anchor,null,null,"ordinary");

    private static PolicyRule Policy(
        string activity,int days,bool inclusive=false,
        string agency="AGY-A",DateOnly? effective=null) =>
        new("POL-"+activity,"SYNTHETIC",activity,
            "SYNTHETIC-DOCUMENT","fixture",
            effective ?? new DateOnly(2026,1,1),null,
            System.Text.Json.JsonSerializer.Serialize(new {
                calendar_days=days,anchor_is_day_one=inclusive
            }),1,new RecordStamp(
                agency,new DateTimeOffset(
                    2026,1,1,0,0,0,TimeSpan.Zero),"fixture"));

    private static StaffingTimingCalculation Calculate(
        StaffingTimingAnchors anchors,DateOnly? authorization=null) =>
        StaffingTimingRules.Calculate(
            anchors,authorization ?? Anchor,
            Policy("nyc_service_start",14),
            Policy("state_service_start",30),Today);

    [Fact]
    public void Ordinary_dates_retain_independent_policy_sources()
    {
        var result=Calculate(Anchors());

        Assert.Equal(new DateOnly(2026,10,26),
            result.NycExpectation?.Due);

        Assert.Equal(new DateOnly(2026,11,11),
            result.StateOutsideLimit?.Due);

        Assert.Equal(new DateOnly(2026,10,26),
            result.EarliestOrdinaryPolicyDate);

        Assert.Equal("POL-nyc_service_start",
            result.NycExpectation?.PolicyId);

        Assert.Contains(
            "independent_timing_evidence_review_required",
            result.ReviewReasons);
    }

    [Fact]
    public void Earlier_state_clock_is_retained()
    {
        var result=Calculate(Anchors() with {
            ProjectedInitiationOn=Anchor.AddDays(-20)
        });

        Assert.Equal(Anchor.AddDays(10),
            result.EarliestOrdinaryPolicyDate);

        Assert.Contains("projection_precedes_written_consent",
            result.ReviewReasons);
    }

    [Fact]
    public void Missing_anchor_is_not_inferred_from_authorized_start()
    {
        var result=Calculate(Anchors() with {
            ParentSignatureOn=null
        });

        Assert.Null(result.NycExpectation);
        Assert.Null(result.EarliestOrdinaryPolicyDate);
        Assert.NotNull(result.StateOutsideLimit);

        Assert.Contains("parent_signature_missing",
            result.ReviewReasons);
    }

    [Fact]
    public void Missing_policy_cannot_supply_a_deadline()
    {
        var result=StaffingTimingRules.Calculate(
            Anchors(),Anchor,null,
            Policy("state_service_start",30),Today);

        Assert.Null(result.NycExpectation);
        Assert.Contains("nyc_clock_requires_review",
            result.ReviewReasons);
    }

    [Fact]
    public void Later_policy_cannot_replace_original_anchor_policy()
    {
        var result=StaffingTimingRules.Calculate(
            Anchors(),Anchor,
            Policy("nyc_service_start",14,
                effective:Anchor.AddDays(1)),
            Policy("state_service_start",30),Today);

        Assert.Null(result.NycExpectation);
    }

    [Theory]
    [InlineData("device")]
    [InlineData("unknown")]
    public void Device_status_never_automatically_extends_clock(
        string applicability)
    {
        var result=Calculate(Anchors() with {
            DeviceApplicability=applicability
        });

        Assert.Equal(Anchor.AddDays(14),
            result.EarliestOrdinaryPolicyDate);

        Assert.Contains("device_exception_review_required",
            result.ReviewReasons);
    }

    [Fact]
    public void Reported_later_projection_preserves_original_clock()
    {
        var result=Calculate(Anchors() with {
            LaterProjectionOn=Anchor.AddDays(20),
            LaterProjectionReference="REPORTED-APPROVAL"
        });

        Assert.Equal(Anchor.AddDays(30),
            result.StateOutsideLimit?.Due);

        Assert.Contains("later_projection_approval_review_required",
            result.ReviewReasons);
    }

    [Fact]
    public void Later_projection_requires_separate_evidence_reference()
    {
        Assert.Throws<ArgumentException>(() =>
            Calculate(Anchors() with {
                LaterProjectionOn=Anchor.AddDays(20)
            }));
    }

    [Fact]
    public void Future_written_consent_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            Calculate(Anchors() with {
                WrittenConsentOn=Today.AddDays(1)
            }));
    }

    [Fact]
    public void Separate_recorded_dates_remain_explicit()
    {
        var result=Calculate(Anchors() with {
            WrittenConsentOn=Anchor.AddDays(1)
        },Anchor.AddDays(2));

        Assert.Contains("signature_and_consent_dates_differ",
            result.ReviewReasons);

        Assert.Contains("authorized_and_projected_start_differ",
            result.ReviewReasons);

        Assert.Equal(Anchor.AddDays(2),
            result.OriginalAuthorizedStart);
    }

    [Fact]
    public void Policy_from_different_agency_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingTimingRules.Calculate(
                Anchors(),Anchor,
                Policy("nyc_service_start",14),
                Policy("state_service_start",30,agency:"AGY-B"),
                Today));
    }

    [Fact]
    public void Counting_convention_comes_from_policy()
    {
        var result=StaffingTimingRules.Calculate(
            Anchors(),Anchor,
            Policy("nyc_service_start",14,inclusive:true),
            Policy("state_service_start",30),Today);

        Assert.Equal(Anchor.AddDays(13),
            result.NycExpectation?.Due);
    }

    [Fact]
    public void Consistent_ordinary_dates_need_only_independent_review()
    {
        Assert.Equal(
            new[] { "independent_timing_evidence_review_required" },
            Calculate(Anchors()).ReviewReasons);
    }

    [Fact]
    public void Missing_facts_are_each_reported_without_a_deadline()
    {
        var result=StaffingTimingRules.Calculate(
            new(null,null,null,null,null,"ordinary"),null,
            Policy("nyc_service_start",14),
            Policy("state_service_start",30),Today);

        Assert.Equal(
            new[] {
                "independent_timing_evidence_review_required",
                "parent_signature_missing",
                "written_consent_missing",
                "projected_initiation_missing",
                "original_authorized_start_missing",
                "nyc_clock_requires_review",
                "state_clock_requires_review"
            },
            result.ReviewReasons);

        Assert.Null(result.NycExpectation);
        Assert.Null(result.StateOutsideLimit);
        Assert.Null(result.EarliestOrdinaryPolicyDate);
        Assert.Null(result.OriginalAuthorizedStart);
    }

    [Fact]
    public void State_clock_requires_policy_effective_on_projection()
    {
        var missing=StaffingTimingRules.Calculate(
            Anchors(),Anchor,
            Policy("nyc_service_start",14),null,Today);

        var later=StaffingTimingRules.Calculate(
            Anchors(),Anchor,
            Policy("nyc_service_start",14),
            Policy("state_service_start",30,
                effective:Anchor.AddDays(1)),Today);

        foreach (var result in new[] { missing,later })
        {
            Assert.Null(result.StateOutsideLimit);
            Assert.Null(result.EarliestOrdinaryPolicyDate);
            Assert.NotNull(result.NycExpectation);
            Assert.Contains("state_clock_requires_review",
                result.ReviewReasons);
        }
    }

    [Fact]
    public void Policies_cannot_be_supplied_for_the_wrong_clock()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingTimingRules.Calculate(
                Anchors(),Anchor,
                Policy("state_service_start",14),
                Policy("state_service_start",30),Today));

        Assert.Throws<ArgumentException>(() =>
            StaffingTimingRules.Calculate(
                Anchors(),Anchor,
                Policy("nyc_service_start",14),
                Policy("nyc_service_start",30),Today));
    }

    [Fact]
    public void Facts_may_be_dated_on_but_not_after_the_occurrence()
    {
        StaffingTimingRules.Validate(
            Anchors() with {
                ParentSignatureOn=Today,WrittenConsentOn=Today
            },Today);

        Assert.Throws<ArgumentException>(() =>
            StaffingTimingRules.Validate(
                Anchors() with {
                    ParentSignatureOn=Today.AddDays(1)
                },Today));
    }

    [Fact]
    public void Device_applicability_must_be_explicit()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingTimingRules.Validate(
                Anchors() with { DeviceApplicability="" },Today));

        Assert.Throws<ArgumentNullException>(() =>
            StaffingTimingRules.Validate(null!,Today));
    }

    [Fact]
    public void Later_projection_must_follow_an_original_projection()
    {
        var later=Anchors() with {
            LaterProjectionOn=Anchor.AddDays(1),
            LaterProjectionReference="REPORTED-APPROVAL"
        };

        StaffingTimingRules.Validate(later,Today);

        foreach (var invalid in new[] {
            later with { ProjectedInitiationOn=null },
            later with { LaterProjectionOn=Anchor },
            later with { LaterProjectionReference=" " },
            later with { LaterProjectionOn=null }
        })
            Assert.Throws<ArgumentException>(() =>
                StaffingTimingRules.Validate(invalid,Today));
    }

    [Fact]
    public void Same_day_projection_does_not_precede_consent()
    {
        Assert.DoesNotContain("projection_precedes_written_consent",
            Calculate(Anchors()).ReviewReasons);

        Assert.DoesNotContain("projection_precedes_written_consent",
            Calculate(Anchors() with {
                ProjectedInitiationOn=Anchor.AddDays(1)
            }).ReviewReasons);
    }
}
