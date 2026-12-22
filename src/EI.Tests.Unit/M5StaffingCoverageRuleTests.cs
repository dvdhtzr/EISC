using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingCoverageRuleTests
{
    private static readonly DateOnly Date=new(2026,12,14);
    private static readonly DateTimeOffset Now=
        new(2026,12,14,15,0,0,TimeSpan.Zero);

    private static StaffingScheduleRequirement Need() =>
        new("CASE","SERVICE","AUTH",1,2,30,"home","home",
            true,Date.AddDays(-1),Date.AddDays(90));

    private static FamilyStaffingPreferences Preferences() =>
        new("CASE","SERVICE","PREFERENCE",["home"],["home"],[],"en");

    private static ReportedStaffingOffer Offer(
        string provider,DayOfWeek day,int hour,int minute=0)
    {
        var start=new TimeOnly(hour,minute);

        return new("CASE","SERVICE","AUTH",1,"EVENT-"+provider,
            provider,"PERSON-"+provider,"home","home",["en"],
            [new(day,start,start.AddMinutes(30))],
            Date,Now.AddHours(-1),Now.AddHours(1));
    }

    [Fact]
    public void Independent_providers_can_offer_complementary_slots()
    {
        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(Offer("A",DayOfWeek.Monday,15),true),
                new(Offer("B",DayOfWeek.Wednesday,15),false)
            ],Date,Now);

        Assert.Equal(2,result.PotentialVisits);
        Assert.Equal(0,result.RemainingPotentialVisits);
        Assert.Equal(1,result.FamilySelectedVisits);
        Assert.Equal(1,result.RemainingSelectedVisits);
        Assert.False(result.CompetingSlots);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void Identical_or_overlapping_slots_count_once(int minute)
    {
        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(Offer("A",DayOfWeek.Monday,15),true),
                new(Offer("B",DayOfWeek.Monday,15,minute),true)
            ],Date,Now);

        Assert.Equal(1,result.PotentialVisits);
        Assert.Equal(1,result.FamilySelectedVisits);
        Assert.True(result.CompetingSlots);
    }

    [Fact]
    public void Expired_offer_is_excluded_even_if_family_selected_it()
    {
        var expired=Offer("B",DayOfWeek.Wednesday,15) with {
            ExpiresAt=Now
        };

        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(Offer("A",DayOfWeek.Monday,15),true),
                new(expired,true)
            ],Date,Now);

        Assert.Equal(1,result.PotentialVisits);
        Assert.Equal(1,result.FamilySelectedVisits);
    }

    [Fact]
    public void Unknown_preferences_do_not_imply_zero_or_full_coverage()
    {
        var result=StaffingCoverageRules.Calculate(
            Need(),null,[],Date,Now);

        Assert.Null(result.PotentialVisits);
        Assert.Null(result.FamilySelectedVisits);
    }

    [Fact]
    public void Practitioner_uncertainty_is_retained()
    {
        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [new(Offer("A",DayOfWeek.Monday,15) with {
                PractitionerId=null
            },false)],Date,Now);

        Assert.Equal(1,result.PotentialVisits);
        Assert.Equal(1,result.UnidentifiedPractitionerOffers);
        Assert.Equal(0,result.FamilySelectedVisits);
    }

    [Fact]
    public void Common_start_cannot_exceed_authorized_end()
    {
        var result=StaffingCoverageRules.Calculate(
            Need() with { AuthorizationEnd=Date.AddDays(2) },
            Preferences(),
            [
                new(Offer("A",DayOfWeek.Monday,15),true),
                new(Offer("B",DayOfWeek.Wednesday,15) with {
                    AvailableFrom=Date.AddDays(2)
                },false)
            ],Date,Now);

        Assert.Equal(1,result.PotentialVisits);
        Assert.Equal(Date.AddDays(2),result.CommonAvailableFrom);
    }

    [Fact]
    public void Family_response_targets_older_still_current_offer()
    {
        var active=StaffingCoverageRules.ActiveOffers(
            [
                new(1,"open_search","searching",null,null,false),
                new(2,"record_offer","offer_reported","A",null,true),
                new(3,"record_offer","offer_reported","B",null,true),
                new(4,"record_family_choice","choice_reported","A",2,false),
                new(5,"record_family_choice","offer_declined","B",3,false)
            ]);

        Assert.Equal("selected",active[2]);
        Assert.Equal("declined",active[3]);
    }

    [Fact]
    public void Revised_offer_does_not_carry_previous_family_selection()
    {
        var active=StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,"record_family_choice","choice_reported","A",1,false),
                new(3,"record_offer","offer_reported","A",null,true)
            ]);

        Assert.False(active.ContainsKey(1));
        Assert.Equal("pending",active[3]);
    }

    [Fact]
    public void Replacement_cycle_excludes_prior_offers()
    {
        var active=StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,"open_replacement_search","replacement_searching",
                    null,null,false),
                new(3,"record_offer","offer_reported","B",null,true)
            ]);

        Assert.Single(active);
        Assert.Equal("pending",active[3]);
    }

    [Fact]
    public void Historical_B2_immediate_response_remains_readable()
    {
        var active=StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,"record_family_choice","choice_reported","A",null,false)
            ]);

        Assert.Equal("selected",active[1]);
    }

    [Fact]
    public void Unknown_legacy_relationship_fails_closed()
    {
        var active=StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,"record_offer","offer_reported","B",null,false)
            ]);

        Assert.Empty(active);
    }

    [Fact]
    public void Uncertain_authority_or_preferences_require_review()
    {
        var offers=new StaffingCoverageCandidate[] {
            new(Offer("A",DayOfWeek.Monday,15),true)
        };

        foreach (var result in new[] {
            StaffingCoverageRules.Calculate(
                Need() with { AuthorityCurrent=false },
                Preferences(),offers,Date,Now),
            StaffingCoverageRules.Calculate(
                Need() with { WeeklyVisits=0 },
                Preferences(),offers,Date,Now),
            StaffingCoverageRules.Calculate(
                Need(),Preferences() with { CaseId="OTHER" },
                offers,Date,Now),
            StaffingCoverageRules.Calculate(
                Need(),Preferences() with { ServiceId="OTHER" },
                offers,Date,Now)
        })
        {
            Assert.Equal("review_required",result.Status);
            Assert.Null(result.PotentialVisits);
            Assert.Null(result.RemainingSelectedVisits);
            Assert.False(result.CompetingSlots);
        }
    }

    [Fact]
    public void Status_distinguishes_none_partial_and_full_capacity()
    {
        StaffingCoverage With(params ReportedStaffingOffer[] offers) =>
            StaffingCoverageRules.Calculate(
                Need(),Preferences(),
                offers.Select(o=>new StaffingCoverageCandidate(o,false)),
                Date,Now);

        var none=With();
        var partial=With(Offer("A",DayOfWeek.Monday,15));
        var full=With(
            Offer("A",DayOfWeek.Monday,15),
            Offer("B",DayOfWeek.Wednesday,15));

        Assert.Equal("no_matching_capacity",none.Status);
        Assert.Equal(0,none.PotentialVisits);
        Assert.Equal(2,none.RemainingPotentialVisits);
        Assert.Null(none.CommonAvailableFrom);

        Assert.Equal("partial_potential",partial.Status);
        Assert.Equal(1,partial.RemainingPotentialVisits);

        Assert.Equal("full_potential",full.Status);
        Assert.Equal(0,full.UnidentifiedPractitionerOffers);
    }

    [Fact]
    public void Potential_is_capped_at_weekly_need_without_competition()
    {
        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(Offer("A",DayOfWeek.Monday,15),false),
                new(Offer("B",DayOfWeek.Wednesday,15),false),
                new(Offer("C",DayOfWeek.Friday,15),false)
            ],Date,Now);

        Assert.Equal(2,result.PotentialVisits);
        Assert.Equal(0,result.RemainingPotentialVisits);
        Assert.False(result.CompetingSlots);
    }

    [Fact]
    public void Adjacent_slots_do_not_compete()
    {
        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(Offer("A",DayOfWeek.Monday,15,30),false),
                new(Offer("B",DayOfWeek.Monday,15),false)
            ],Date,Now);

        Assert.Equal(2,result.PotentialVisits);
        Assert.False(result.CompetingSlots);
    }

    [Fact]
    public void Overlap_is_resolved_to_the_most_compatible_visits()
    {
        // The middle slot overlaps both others; choosing the
        // earliest finish keeps the two compatible visits.
        var result=StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(Offer("MIDDLE",DayOfWeek.Monday,15,15),false),
                new(Offer("LAST",DayOfWeek.Monday,15,30),false),
                new(Offer("FIRST",DayOfWeek.Monday,15),false)
            ],Date,Now);

        Assert.Equal(2,result.PotentialVisits);
        Assert.True(result.CompetingSlots);
    }

    [Fact]
    public void Common_start_is_never_before_the_business_date()
    {
        var early=Offer("A",DayOfWeek.Monday,15) with {
            AvailableFrom=Date.AddDays(-1)
        };

        Assert.Equal(Date,StaffingCoverageRules.Calculate(
            Need(),Preferences(),[new(early,false)],
            Date,Now).CommonAvailableFrom);

        Assert.Equal(Date.AddDays(3),StaffingCoverageRules.Calculate(
            Need(),Preferences(),
            [
                new(early,false),
                new(Offer("B",DayOfWeek.Friday,15) with {
                    AvailableFrom=Date.AddDays(3)
                },false)
            ],Date,Now).CommonAvailableFrom);
    }

    [Theory]
    [InlineData("open_search")]
    [InlineData("unrecognized")]
    public void New_or_unknown_operation_clears_prior_capacity(
        string operation)
    {
        Assert.Empty(StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,operation,"searching",null,null,false)
            ]));
    }

    [Fact]
    public void Offer_without_provider_clears_prior_capacity()
    {
        Assert.Empty(StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,"record_offer","offer_reported",null,null,true)
            ]));
    }

    [Fact]
    public void Revisions_are_applied_in_recorded_order()
    {
        var active=StaffingCoverageRules.ActiveOffers(
            [
                new(2,"record_family_choice","choice_reported","A",1,false),
                new(1,"record_offer","offer_reported","A",null,true)
            ]);

        Assert.Equal("selected",active[1]);
    }

    public static TheoryData<StaffingLedgerRevision> UnrelatedResponses =>
        new()
        {
            // Unknown provider, wrong revision, unknown state,
            // no provider, and an unlinked nonconsecutive response.
            new(2,"record_family_choice","choice_reported","B",1,false),
            new(2,"record_family_choice","choice_reported","A",9,false),
            new(2,"record_family_choice","unrecognized","A",1,false),
            new(2,"record_family_choice","choice_reported",null,1,false),
            new(3,"record_family_choice","choice_reported","A",null,false)
        };

    [Theory]
    [MemberData(nameof(UnrelatedResponses))]
    public void Unrelated_family_response_fails_closed(
        StaffingLedgerRevision response)
    {
        Assert.Empty(StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                response
            ]));
    }

    [Fact]
    public void Second_response_to_the_same_offer_fails_closed()
    {
        Assert.Empty(StaffingCoverageRules.ActiveOffers(
            [
                new(1,"record_offer","offer_reported","A",null,true),
                new(2,"record_family_choice","choice_reported","A",1,false),
                new(3,"record_family_choice","offer_declined","A",1,false)
            ]));
    }
}
