using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5CoordinationAttentionRuleTests
{
    private static readonly DateOnly Today=new(2026,12,14);

    private static MonitoringServiceBinding Old() =>
        new("OLD","PLAN",1,"AUTH-OLD",1);

    private static MonitoringServiceBinding Current() =>
        new("CURRENT","PLAN",2,"AUTH-CURRENT",1);

    private static MonthlyMonitoringProjection Empty(
        string rosterStatus="current_plan") =>
        MonthlyMonitoringRules.Project(
            [],[Current()],Today,false,rosterStatus);

    [Fact]
    public void Latest_effective_version_excludes_historical_services()
    {
        var result=MonthlyMonitoringRules.SelectRoster(
            [new("PLAN",1),new("PLAN",2)],
            [Old(),Current()]);

        Assert.Equal("current_plan",result.Status);
        Assert.Equal(Current(),Assert.Single(result.Roster));
    }

    [Fact]
    public void Ambiguous_plan_does_not_select_arbitrary_identity()
    {
        var result=MonthlyMonitoringRules.SelectRoster(
            [new("PLAN",2),new("OTHER",1)],
            [Old(),Current()]);

        Assert.Equal("effective_plan_ambiguous",result.Status);
        Assert.Equal(2,result.Roster.Length);
    }

    [Fact]
    public void Missing_plan_preserves_reviewable_roster()
    {
        var result=MonthlyMonitoringRules.SelectRoster(
            [],[Old(),Current()]);

        Assert.Equal("effective_plan_missing",result.Status);
        Assert.Equal(2,result.Roster.Length);
    }

    [Fact]
    public void Missing_conversation_is_an_operational_action()
    {
        var item=Assert.Single(
            CoordinationAttentionRules.Monthly(Empty(),Today));

        Assert.Equal("monthly_conversation_missing",item.Kind);
        Assert.Equal("review",item.Priority);
        Assert.Null(item.DueOn);
    }

    [Fact]
    public void Ambiguous_roster_requires_explicit_review()
    {
        var monitoring=Empty("effective_plan_ambiguous");

        Assert.Equal("plan_roster_review_required",monitoring.Status);

        Assert.Contains(
            CoordinationAttentionRules.Monthly(monitoring,Today),
            a=>a.Kind=="monitoring_roster_review");
    }

    [Fact]
    public void Actual_contact_commitment_preserves_date_and_owner()
    {
        var monitoring=Empty() with {
            NextContactOn=Today.AddDays(-1),
            NextContactOwnerId="RECORDED-OSC"
        };

        var item=CoordinationAttentionRules.Monthly(
            monitoring,Today).Single(
                a=>a.Kind=="monthly_next_contact");

        Assert.Equal("overdue",item.Priority);
        Assert.Equal(Today.AddDays(-1),item.DueOn);
        Assert.Equal("RECORDED-OSC",item.RecordedOwnerId);
    }

    [Fact]
    public void Contact_due_today_is_not_yet_overdue()
    {
        var monitoring=Empty() with {
            NextContactOn=Today
        };

        var item=CoordinationAttentionRules.Monthly(
            monitoring,Today).Single(
                a=>a.Kind=="monthly_next_contact");

        Assert.Equal("due_today",item.Priority);
    }

    [Fact]
    public void Outstanding_concerns_remain_visible()
    {
        var monitoring=Empty() with {
            OpenConcerns=[
                new("CONCERN","Reported concern",1,
                    DateTimeOffset.UnixEpoch)
            ]
        };

        Assert.Contains(
            CoordinationAttentionRules.Monthly(monitoring,Today),
            a=>a.Kind=="family_concerns_outstanding");
    }

    [Fact]
    public void Historical_service_retains_unresolved_disruption()
    {
        var items=CoordinationAttentionRules.Service(
            false,"historical",false,false,
            true,false,false,"historical");

        Assert.Equal(
            "replacement_review",Assert.Single(items).Kind);
    }

    [Fact]
    public void Historical_service_does_not_create_new_timing_action()
    {
        Assert.Empty(
            CoordinationAttentionRules.Service(
                false,"historical",false,false,
                false,false,false,"historical"));
    }

    [Fact]
    public void Elapsed_appointment_does_not_establish_missed_visit()
    {
        var items=CoordinationAttentionRules.Service(
            true,"current",false,false,
            false,false,true,"ordinary_evidence_reviewed");

        var item=Assert.Single(items);

        Assert.Equal("appointment_outcome_required",item.Kind);
        Assert.Null(item.DueOn);
    }

    [Fact]
    public void Unresolved_policy_exception_is_not_a_new_deadline()
    {
        var items=CoordinationAttentionRules.Service(
            true,"current",false,false,
            false,false,false,"exception_policy_review_required");

        var item=Assert.Single(items);

        Assert.Equal("timing_policy_review",item.Kind);
        Assert.Null(item.DueOn);
        Assert.Equal("review",item.Priority);
    }

    [Fact]
    public void Recorded_replacement_search_does_not_resolve_disruption()
    {
        var items=CoordinationAttentionRules.Service(
            true,"current",false,false,
            true,true,false,"ordinary_evidence_reviewed");

        Assert.Equal(
            "replacement_followup",Assert.Single(items).Kind);
    }

    [Fact]
    public void Current_and_reviewed_service_needs_no_attention()
    {
        Assert.Empty(CoordinationAttentionRules.Service(
            true,"current",false,false,
            false,false,false,"ordinary_evidence_reviewed"));
    }

    [Fact]
    public void Each_service_review_is_reported_separately()
    {
        var items=CoordinationAttentionRules.Service(
            true,"authorization_missing",true,true,
            true,false,true,"independent_review_pending");

        Assert.Equal(
            new[] {
                "delivery_source_review",
                "replacement_review",
                "appointment_outcome_required",
                "service_authority_review",
                "staffing_source_review",
                "timing_evidence_review"
            },
            items.Select(i=>i.Kind).ToArray());

        Assert.All(items,i=>Assert.Equal("review",i.Priority));
    }

    [Fact]
    public void Historical_service_reports_only_delivery_followup()
    {
        var items=CoordinationAttentionRules.Service(
            false,"authorization_missing",true,true,
            false,false,false,"independent_review_pending");

        Assert.Equal(
            "delivery_source_review",Assert.Single(items).Kind);
    }

    [Fact]
    public void Timing_conflict_requires_policy_review()
    {
        var items=CoordinationAttentionRules.Service(
            true,"current",false,false,false,false,false,
            "timing_conflict_or_policy_review_required");

        Assert.Equal("timing_policy_review",Assert.Single(items).Kind);
    }

    [Fact]
    public void Future_contact_is_upcoming()
    {
        var monitoring=Empty() with {
            NextContactOn=Today.AddDays(1)
        };

        var item=CoordinationAttentionRules.Monthly(
            monitoring,Today).Single(
                a=>a.Kind=="monthly_next_contact");

        Assert.Equal("upcoming",item.Priority);
    }

    [Theory]
    [InlineData("current_plan","service_roster_changed")]
    [InlineData("effective_plan_missing","current_month_missing")]
    public void Roster_change_or_uncertain_plan_requires_roster_review(
        string rosterStatus,string status)
    {
        var monitoring=Empty() with {
            RosterStatus=rosterStatus,Status=status
        };

        Assert.Contains(
            CoordinationAttentionRules.Monthly(monitoring,Today),
            a=>a.Kind=="monitoring_roster_review");
    }

    [Fact]
    public void Monitoring_source_correction_requires_review()
    {
        Assert.Contains(
            CoordinationAttentionRules.Monthly(
                Empty() with { SourceReviewRequired=true },Today),
            a=>a.Kind=="monitoring_source_review");
    }
}
