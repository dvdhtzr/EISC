using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingDispositionRuleTests
{
    private static readonly DateOnly Date=new(2026,12,14);

    private static readonly DateTimeOffset Now=
        new(2026,12,14,20,0,0,TimeSpan.Zero);

    private static StaffingContinuityFact Fact(
        int version,int revision,string state,string? link=null) =>
        new(version,revision,"PROVIDER-"+revision,
            "EVENT-"+version,state,Now.AddMinutes(version-100),
            Now.AddMinutes(version-100),link);

    private static StaffingEvidenceFinding Review(int version) =>
        new("EVENT-"+version,"delivery",1,"verified",
            "REVIEW-"+version,Now);

    private static StaffingScheduleRequirement Need() =>
        new("CASE","SERVICE","AUTH",1,2,30,
            "home","home",true,Date.AddDays(-1),Date.AddDays(30));

    private static FamilyStaffingPreferences Preferences() =>
        new("CASE","SERVICE","PREF",["home"],["home"],[],"");

    private static ReportedStaffingOffer Offer(
        int revision,params DayOfWeek[] days) =>
        new("CASE","SERVICE","AUTH",1,"OFFER-"+revision,
            "PROVIDER-"+revision,"PRACTITIONER-"+revision,
            "home","home",[],
            days.Select(day=>new WeeklyStaffingSlot(
                day,new TimeOnly(15,0),new TimeOnly(15,30))).ToArray(),
            Date,Now.AddHours(-2),Now.AddHours(2));

    private static StaffingDisruptionDisposition[] Reconcile(
        StaffingContinuityFact[] reports,
        StaffingEvidenceFinding[]? reviews=null,
        Dictionary<int,ReportedStaffingOffer>? selected=null,
        Dictionary<int,ReportedStaffingOffer>? disrupted=null,
        bool reviewRequired=false) =>
        StaffingReplacementRules.Reconcile(
            reports,reviews ?? [],reviewRequired,
            Need(),Preferences(),selected ?? new(),
            disrupted ?? new(),Date,Now);

    [Fact]
    public void Replacement_search_retains_unaffected_selected_offer()
    {
        var active=StaffingCoverageRules.ActiveOffers([
            new(1,"record_offer","offer_reported","A",null,true),
            new(2,"record_family_choice","choice_reported","A",1,false),
            new(3,"record_offer","offer_reported","B",null,true),
            new(4,"open_replacement_search","replacement_searching",
                null,null,false,true)
        ]);

        Assert.Single(active);
        Assert.Equal("selected",active[1]);
    }

    [Fact]
    public void Service_wide_search_does_not_presume_unaffected_capacity()
    {
        var active=StaffingCoverageRules.ActiveOffers([
            new(1,"record_offer","offer_reported","A",null,true),
            new(2,"record_family_choice","choice_reported","A",1,false),
            new(3,"open_replacement_search","replacement_searching",
                null,null,false,false)
        ]);

        Assert.Empty(active);
    }

    [Fact]
    public void Planned_retry_does_not_resolve_missed_start()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"missed_start_reported"),
            Fact(2,1,"start_planned")
        ]));

        Assert.False(result.Resolved);
        Assert.Equal("EVENT-1",result.SourceEventId);
    }

    [Fact]
    public void Unverified_start_does_not_resolve_missed_start()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"missed_start_reported"),
            Fact(2,1,"start_reported_unverified")
        ]));

        Assert.False(result.Resolved);
    }

    [Fact]
    public void Reviewed_same_offer_start_resolves_missed_appointment()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"missed_start_reported"),
            Fact(2,1,"start_reported_unverified")
        ],[Review(2)]));

        Assert.True(result.Resolved);
        Assert.Equal("same_offer_start_reviewed",result.Status);
    }

    [Fact]
    public void Reviewed_service_resumption_does_not_clear_provider_departure()
    {
        var results=Reconcile([
            Fact(1,1,"provider_departure_reported"),
            Fact(2,0,"interruption_reported"),
            Fact(3,0,"reported_resume_unverified")
        ],[Review(3)]);

        Assert.False(results.Single(r=>r.OfferRevision==1).Resolved);
        Assert.True(results.Single(r=>r.OfferRevision==0).Resolved);
    }

    [Fact]
    public void Exact_linked_reviewed_capacity_can_resolve_departure()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"provider_departure_reported"),
            Fact(2,2,"provider_commitment_reported"),
            Fact(3,2,"start_reported_unverified","EVENT-1"),
            Fact(4,3,"start_reported_unverified")
        ],[Review(3),Review(4)],
        new() {
            [2]=Offer(2,DayOfWeek.Monday),
            [3]=Offer(3,DayOfWeek.Wednesday)
        },
        new() {
            [1]=Offer(1,DayOfWeek.Monday)
        }));

        Assert.True(result.Resolved);
        Assert.Equal("linked_replacement_reviewed",result.Status);
        Assert.Equal("EVENT-3",
            Assert.Single(result.VerifiedReplacementSourceIds));
    }

    [Fact]
    public void Partial_linked_capacity_does_not_resolve_departure()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"provider_departure_reported"),
            Fact(2,2,"provider_commitment_reported"),
            Fact(3,2,"start_reported_unverified","EVENT-1")
        ],[Review(3)],
        new() {
            [2]=Offer(2,DayOfWeek.Monday)
        },
        new() {
            [1]=Offer(1,DayOfWeek.Monday,DayOfWeek.Wednesday)
        }));

        Assert.False(result.Resolved);
        Assert.Equal(
            "linked_delivery_capacity_review_required",result.Status);
    }

    [Fact]
    public void One_replacement_link_cannot_resolve_two_departures()
    {
        var results=Reconcile([
            Fact(1,1,"provider_departure_reported"),
            Fact(2,2,"provider_departure_reported"),
            Fact(3,3,"provider_commitment_reported"),
            Fact(4,3,"start_reported_unverified","EVENT-1")
        ],[Review(4)],
        new() {
            [3]=Offer(3,DayOfWeek.Monday,DayOfWeek.Wednesday)
        },
        new() {
            [1]=Offer(1,DayOfWeek.Monday),
            [2]=Offer(2,DayOfWeek.Wednesday)
        });

        Assert.True(results.Single(r=>r.OfferRevision==1).Resolved);
        Assert.False(results.Single(r=>r.OfferRevision==2).Resolved);
    }

    [Fact]
    public void Unrelated_reviewed_start_is_not_replacement_evidence()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"provider_departure_reported"),
            Fact(2,2,"provider_commitment_reported"),
            Fact(3,2,"start_reported_unverified")
        ],[Review(3)],
        new() {
            [2]=Offer(2,DayOfWeek.Monday,DayOfWeek.Wednesday)
        },
        new() {
            [1]=Offer(1,DayOfWeek.Monday)
        }));

        Assert.False(result.Resolved);
        Assert.Empty(result.VerifiedReplacementSourceIds);
    }

    [Fact]
    public void Corrected_source_prevents_unqualified_reconciliation()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"missed_start_reported"),
            Fact(2,1,"start_reported_unverified")
        ],[Review(2)],reviewRequired:true));

        Assert.False(result.Resolved);
        Assert.Equal("delivery_source_review_required",result.Status);
    }

    [Fact]
    public void Reviewed_exception_document_does_not_extend_clock()
    {
        var anchors=new StaffingTimingAnchors(
            Date,Date,Date,null,null,"device");

        var calculation=new StaffingTimingCalculation(
            null,null,Date.AddDays(14),Date,
            ["independent_timing_evidence_review_required"]);

        var reviews=StaffingEvidenceRules.RequiredTimingKinds(anchors)
            .Select(kind=>new StaffingEvidenceFinding(
                "TIMING",kind,1,"verified",kind,Now))
            .Append(new StaffingEvidenceFinding(
                "TIMING","exception_disposition",1,
                "verified","EXCEPTION",Now));

        var result=StaffingEvidenceRules.AssessTiming(
            "TIMING",anchors,calculation,false,reviews);

        Assert.Equal("exception_policy_review_required",result.Status);
        Assert.Equal(
            "exception_document_reviewed_policy_unestablished",
            result.ExceptionDisposition);
        Assert.Equal("EXCEPTION",result.ExceptionReviewId);
        Assert.Null(result.EvidenceReviewedOrdinaryDate);
        Assert.Equal(Date.AddDays(14),
            calculation.EarliestOrdinaryPolicyDate);
    }

    [Fact]
    public void Rejected_exception_preserves_original_clock()
    {
        var anchors=new StaffingTimingAnchors(
            Date,Date,Date,null,null,"device");

        var calculation=new StaffingTimingCalculation(
            null,null,Date.AddDays(14),Date,[]);

        var reviews=StaffingEvidenceRules.RequiredTimingKinds(anchors)
            .Select(kind=>new StaffingEvidenceFinding(
                "TIMING",kind,1,"verified",kind,Now))
            .Append(new StaffingEvidenceFinding(
                "TIMING","exception_disposition",1,
                "rejected","EXCEPTION",Now));

        var result=StaffingEvidenceRules.AssessTiming(
            "TIMING",anchors,calculation,false,reviews);

        Assert.Equal("exception_not_established",
            result.ExceptionDisposition);
        Assert.Equal("exception_policy_review_required",result.Status);
        Assert.Null(result.EvidenceReviewedOrdinaryDate);
        Assert.Equal(Date.AddDays(14),
            calculation.EarliestOrdinaryPolicyDate);
    }

    [Theory]
    [InlineData("interruption_reported",true)]
    [InlineData("provider_departure_reported",true)]
    [InlineData("missed_start_reported",true)]
    [InlineData("start_planned",false)]
    public void Disruption_states_are_explicit(string state,bool expected) =>
        Assert.Equal(expected,StaffingReplacementRules.IsDisruption(state));

    [Fact]
    public void Unresolved_disruption_retains_its_reported_facts()
    {
        var fact=Fact(1,1,"provider_departure_reported") with {
            KnownAt=Now
        };

        var result=Assert.Single(Reconcile([fact]));

        Assert.Equal(fact.Version,result.Version);
        Assert.Equal(fact.ProviderId,result.ProviderId);
        Assert.Equal(fact.State,result.State);
        Assert.Equal(fact.ReportedAt,result.ReportedAt);
        Assert.Equal(fact.KnownAt,result.KnownAt);
        Assert.Equal("replacement_followup_required",result.Status);
        Assert.Empty(result.VerifiedReplacementSourceIds);
    }

    [Fact]
    public void Latest_disruption_per_offer_is_listed_newest_first()
    {
        var results=Reconcile([
            Fact(3,1,"provider_departure_reported"),
            Fact(1,1,"missed_start_reported"),
            Fact(4,2,"missed_start_reported"),
            Fact(2,3,"start_planned")
        ]);

        Assert.Equal(new[] { 4,3 },
            results.Select(r=>r.Version).ToArray());
    }

    [Fact]
    public void Reviewed_resumption_names_its_source()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,0,"interruption_reported"),
            Fact(2,0,"reported_resume_unverified")
        ],[Review(2)]));

        Assert.True(result.Resolved);
        Assert.Equal("service_resumption_reviewed",result.Status);
        Assert.Equal("EVENT-2",
            Assert.Single(result.VerifiedReplacementSourceIds));
    }

    [Fact]
    public void Resumption_must_be_reviewed_and_not_predate_interruption()
    {
        var interruption=Fact(1,0,"interruption_reported");
        var resume=Fact(2,0,"reported_resume_unverified");

        Assert.False(Assert.Single(
            Reconcile([interruption,resume])).Resolved);

        Assert.False(Assert.Single(Reconcile([
            interruption,
            resume with {
                ReportedAt=interruption.ReportedAt.AddTicks(-1)
            }
        ],[Review(2)])).Resolved);

        Assert.True(Assert.Single(Reconcile([
            interruption,
            resume with { ReportedAt=interruption.ReportedAt }
        ],[Review(2)])).Resolved);
    }

    [Fact]
    public void Same_offer_start_must_not_predate_missed_appointment()
    {
        var missed=Fact(1,1,"missed_start_reported");
        var start=Fact(2,1,"start_reported_unverified");

        Assert.False(Assert.Single(Reconcile([
            missed,
            start with { ReportedAt=missed.ReportedAt.AddTicks(-1) }
        ],[Review(2)])).Resolved);

        var result=Assert.Single(Reconcile([
            missed,
            start with { ReportedAt=missed.ReportedAt }
        ],[Review(2)]));

        Assert.True(result.Resolved);
        Assert.Equal("EVENT-2",
            Assert.Single(result.VerifiedReplacementSourceIds));
    }

    [Fact]
    public void Same_offer_start_does_not_resolve_a_departure()
    {
        var result=Assert.Single(Reconcile([
            Fact(1,1,"provider_departure_reported"),
            Fact(2,1,"start_reported_unverified")
        ],[Review(2)]));

        Assert.False(result.Resolved);
        Assert.Equal("replacement_followup_required",result.Status);
    }

    private static StaffingDisruptionDisposition Replacement(
        StaffingContinuityFact? commitment=null,
        StaffingContinuityFact? start=null,
        ReportedStaffingOffer? selected=null,
        ReportedStaffingOffer? disrupted=null) =>
        Assert.Single(Reconcile([
            Fact(5,1,"provider_departure_reported"),
            commitment ?? Fact(6,2,"provider_commitment_reported"),
            start ?? Fact(7,2,"start_reported_unverified","EVENT-5")
        ],[Review(7)],
        new() {
            [2]=selected ??
                Offer(2,DayOfWeek.Monday,DayOfWeek.Wednesday)
        },
        new() {
            [1]=disrupted ??
                Offer(1,DayOfWeek.Monday,DayOfWeek.Wednesday)
        }));

    [Fact]
    public void Complete_replacement_sequence_resolves_departure()
    {
        var result=Replacement();

        Assert.True(result.Resolved);
        Assert.Equal("linked_replacement_reviewed",result.Status);
    }

    [Fact]
    public void Broken_replacement_sequence_is_not_linked()
    {
        var departedAt=Fact(5,1,"provider_departure_reported").ReportedAt;

        foreach (var result in new[] {
            // Commitment predates the departure.
            Replacement(commitment:
                Fact(4,2,"provider_commitment_reported")),
            // Commitment follows the start.
            Replacement(commitment:
                Fact(8,3,"provider_commitment_reported")),
            // No commitment, only a plan.
            Replacement(commitment:Fact(6,2,"start_planned")),
            // Commitment belongs to a different offer.
            Replacement(commitment:
                Fact(6,3,"provider_commitment_reported")),
            // Start predates the departure.
            Replacement(start:
                Fact(7,2,"start_reported_unverified","EVENT-5") with {
                    ReportedAt=departedAt.AddTicks(-1)
                }),
            // Practitioner is not identified.
            Replacement(selected:
                Offer(2,DayOfWeek.Monday,DayOfWeek.Wednesday) with {
                    PractitionerId=" "
                })
        })
        {
            Assert.False(result.Resolved);
            Assert.Equal("replacement_followup_required",result.Status);
            Assert.Empty(result.VerifiedReplacementSourceIds);
        }
    }

    [Fact]
    public void Disrupted_offer_must_match_current_authorization()
    {
        var original=Offer(1,DayOfWeek.Monday,DayOfWeek.Wednesday);

        foreach (var disrupted in new[] {
            original with { AuthorizationId="OTHER" },
            original with { AuthorizationVersion=2 },
            original with { Visits=[] }
        })
        {
            var result=Replacement(disrupted:disrupted);

            Assert.False(result.Resolved);
            Assert.Equal("linked_delivery_capacity_review_required",
                result.Status);
        }
    }

    [Fact]
    public void Replacement_must_restore_full_weekly_coverage()
    {
        // One linked visit covers the lost offer, but reviewed
        // delivery still falls short of the weekly requirement.
        var result=Replacement(
            selected:Offer(2,DayOfWeek.Monday),
            disrupted:Offer(1,DayOfWeek.Monday));

        Assert.False(result.Resolved);
        Assert.Equal("linked_delivery_capacity_review_required",
            result.Status);
    }
}
