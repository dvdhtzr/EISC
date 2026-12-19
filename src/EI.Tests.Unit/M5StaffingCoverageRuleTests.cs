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
}
