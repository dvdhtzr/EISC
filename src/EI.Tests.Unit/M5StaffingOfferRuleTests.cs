using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingOfferRuleTests
{
    private static readonly DateOnly Today = new(2026,12,14);
    private static readonly DateTimeOffset Now =
        new(2026,12,14,15,0,0,TimeSpan.Zero);

    private static WeeklyStaffingSlot Slot(
        DayOfWeek day,int startHour,int startMinute,
        int endHour,int endMinute) =>
        new(day,new(startHour,startMinute),new(endHour,endMinute));

    private static StaffingScheduleRequirement Need() =>
        new("CASE-A","SPEECH","AUTH-A",1,2,30,
            "home","home",true,
            Today.AddDays(-30),Today.AddDays(90));

    private static FamilyStaffingPreferences Preferences() =>
        new("CASE-A","SPEECH","FAMILY-EVENT",
            ["home"],["home"],
            [
                Slot(DayOfWeek.Monday,15,0,18,0),
                Slot(DayOfWeek.Wednesday,15,0,18,0)
            ],
            "en");

    private static ReportedStaffingOffer Offer() =>
        new("CASE-A","SPEECH","AUTH-A",1,
            "OFFER-EVENT","PROVIDER-A","PRACTITIONER-A",
            "home","home",["en"],
            [
                Slot(DayOfWeek.Monday,15,0,15,30),
                Slot(DayOfWeek.Wednesday,16,0,16,30)
            ],
            Today,Now.AddHours(-1),Now.AddHours(1));

    private static StaffingOfferMatch Match(
        ReportedStaffingOffer offer) =>
        StaffingOfferRules.Evaluate(
            Need(),Preferences(),offer,Today,Now);

    [Fact]
    public void Full_reported_match()
    {
        var result=Match(Offer());

        Assert.Equal("full_match",result.Status);
        Assert.Equal(2,result.MatchingVisits);
        Assert.Equal(0,result.RemainingVisits);
        Assert.True(result.PractitionerIdentified);
    }

    [Fact]
    public void Partial_offer_retains_remaining_need()
    {
        var result=Match(Offer() with
        {
            Visits=[Slot(DayOfWeek.Monday,15,0,15,30)]
        });

        Assert.Equal("partial_match",result.Status);
        Assert.Equal(1,result.MatchingVisits);
        Assert.Equal(1,result.RemainingVisits);
    }

    [Fact]
    public void Unidentified_practitioner_is_explicit()
    {
        var result=Match(Offer() with { PractitionerId=null });

        Assert.Equal(2,result.MatchingVisits);
        Assert.False(result.PractitionerIdentified);
    }

    [Fact]
    public void Unknown_preferences_do_not_imply_acceptance()
    {
        var result=StaffingOfferRules.Evaluate(
            Need(),null,Offer(),Today,Now);

        Assert.Equal("preferences_unassessed",result.Status);
        Assert.Null(result.MatchingVisits);
        Assert.Null(result.RemainingVisits);
    }

    [Fact]
    public void Explicit_unconstrained_preferences_are_distinct()
    {
        var preferences=Preferences() with
        {
            AllowedModes=[],
            AllowedLocations=[],
            Availability=[],
            RequiredLanguage=""
        };

        var result=StaffingOfferRules.Evaluate(
            Need(),preferences,Offer(),Today,Now);

        Assert.Equal("full_match",result.Status);
    }

    [Fact]
    public void Offer_expiring_now_is_not_current()
    {
        var result=Match(Offer() with { ExpiresAt=Now });

        Assert.Equal("offer_expired",result.Status);
        Assert.Null(result.MatchingVisits);
    }

    [Fact]
    public void Duplicate_slots_do_not_inflate_capacity()
    {
        var slot=Slot(DayOfWeek.Monday,15,0,15,30);

        var result=Match(Offer() with { Visits=[slot,slot] });

        Assert.Equal("offer_review_required",result.Status);
        Assert.Null(result.MatchingVisits);
    }

    [Fact]
    public void Overlapping_slots_do_not_inflate_capacity()
    {
        var result=Match(Offer() with
        {
            Visits=
            [
                Slot(DayOfWeek.Monday,15,0,15,30),
                Slot(DayOfWeek.Monday,15,15,15,45)
            ]
        });

        Assert.Equal("offer_review_required",result.Status);
    }

    [Fact]
    public void Adjacent_visits_are_not_overlapping()
    {
        var result=Match(Offer() with
        {
            Visits=
            [
                Slot(DayOfWeek.Monday,15,0,15,30),
                Slot(DayOfWeek.Monday,15,30,16,0)
            ]
        });

        // Capacity only: daily distribution still requires
        // separate approved schedule and family choice.
        Assert.Equal(2,result.MatchingVisits);
    }

    [Theory]
    [InlineData(14,30,15,0)]
    [InlineData(17,45,18,15)]
    [InlineData(15,0,15,15)]
    [InlineData(15,0,16,0)]
    public void Time_window_and_visit_duration_must_match(
        int sh,int sm,int eh,int em)
    {
        var result=Match(Offer() with
        {
            Visits=[Slot(DayOfWeek.Monday,sh,sm,eh,em)]
        });

        Assert.Equal("no_matching_capacity",result.Status);
        Assert.Equal(0,result.MatchingVisits);
        Assert.Equal(2,result.RemainingVisits);
    }

    [Fact]
    public void Different_service_cannot_supply_capacity()
    {
        Assert.Equal("offer_authority_mismatch",
            Match(Offer() with { ServiceId="SPECIAL" }).Status);
    }

    [Fact]
    public void Different_case_cannot_supply_capacity()
    {
        Assert.Equal("offer_authority_mismatch",
            Match(Offer() with { CaseId="CASE-B" }).Status);
    }

    [Fact]
    public void Stale_authorization_requires_review()
    {
        Assert.Equal("offer_authority_mismatch",
            Match(Offer() with { AuthorizationVersion=2 }).Status);
    }

    [Fact]
    public void Telehealth_does_not_replace_home_authority()
    {
        Assert.Equal("plan_mismatch",
            Match(Offer() with { Mode="telehealth" }).Status);
    }

    [Fact]
    public void Language_constraint_must_match()
    {
        var result=Match(Offer() with { Languages=["es"] });

        Assert.Equal("preference_mismatch",result.Status);
        Assert.Equal(2,result.RemainingVisits);
    }

    [Fact]
    public void Proposed_start_after_authorization_is_held()
    {
        Assert.Equal("start_outside_authority",
            Match(Offer() with
            {
                AvailableFrom=Today.AddDays(91)
            }).Status);
    }

    [Fact]
    public void Unqualified_authority_blocks_matching()
    {
        var result=StaffingOfferRules.Evaluate(
            Need() with { AuthorityCurrent=false },
            Preferences(),Offer(),Today,Now);

        Assert.Equal("authority_review_required",result.Status);
        Assert.Null(result.MatchingVisits);
    }

    [Fact]
    public void Slots_outside_remaining_authority_do_not_count()
    {
        var result=StaffingOfferRules.Evaluate(
            Need() with { AuthorizationEnd=Today },
            Preferences(),Offer(),Today,Now);

        Assert.Equal("partial_match",result.Status);
        Assert.Equal(1,result.MatchingVisits);
        Assert.Equal(1,result.RemainingVisits);
    }

    [Fact]
    public void Invalid_slot_is_not_a_valid_offer()
    {
        Assert.Equal("offer_review_required",
            Match(Offer() with
            {
                Visits=[Slot(DayOfWeek.Monday,16,0,15,0)]
            }).Status);
    }
}
