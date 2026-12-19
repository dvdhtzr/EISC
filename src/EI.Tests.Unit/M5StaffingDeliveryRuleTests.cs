using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingDeliveryRuleTests
{
    private static readonly DateTimeOffset Now=
        new(2026,12,14,20,0,0,TimeSpan.Zero);

    private static readonly DateTimeOffset Appointment=
        Now.AddHours(-1);

    private static StaffingDeliveryState Commitment() =>
        new("provider_commitment_reported",Now.AddDays(-2),null);

    private static StaffingDeliveryState Planned() =>
        new("start_planned",Now.AddDays(-1),Appointment);

    [Fact]
    public void Commitment_is_not_a_planned_or_verified_visit()
    {
        var result=StaffingDeliveryRules.Advance(
            null,"provider_commitment",Now,null,Now);

        Assert.Equal("provider_commitment_reported",result.State);
        Assert.Null(result.PlannedStart);
    }

    [Fact]
    public void Planning_preserves_report_and_appointment_times()
    {
        var result=StaffingDeliveryRules.Advance(
            Commitment(),"plan_start",Now,Now.AddDays(1),Now);

        Assert.Equal("start_planned",result.State);
        Assert.Equal(Now,result.ReportedAt);
        Assert.Equal(Now.AddDays(1),result.PlannedStart);
    }

    [Theory]
    [InlineData("missed_start","missed_start_reported")]
    [InlineData("reported_start","start_reported_unverified")]
    public void Outcome_retains_original_planned_appointment(
        string operation,string expected)
    {
        var result=StaffingDeliveryRules.Advance(
            Planned(),operation,Now,null,Now);

        Assert.Equal(expected,result.State);
        Assert.Equal(Appointment,result.PlannedStart);
    }

    [Fact]
    public void Missed_appointment_can_be_replanned_without_erasing_history()
    {
        var missed=StaffingDeliveryRules.Advance(
            Planned(),"missed_start",Now,null,Now);

        var next=StaffingDeliveryRules.Advance(
            missed,"plan_start",Now,Now.AddDays(2),Now);

        Assert.Equal(Appointment,missed.PlannedStart);
        Assert.Equal(Now.AddDays(2),next.PlannedStart);
    }

    [Theory]
    [InlineData("missed_start")]
    [InlineData("reported_start")]
    public void Appointment_must_have_elapsed(string operation)
    {
        var future=Planned() with { PlannedStart=Now.AddHours(1) };

        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                future,operation,Now,null,Now));
    }

    [Fact]
    public void Cannot_plan_without_provider_commitment()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                null,"plan_start",Now,Now.AddDays(1),Now));
    }

    [Fact]
    public void Duplicate_commitment_is_not_a_new_transition()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                Commitment(),"provider_commitment",Now,null,Now));
    }

    [Fact]
    public void Future_report_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                null,"provider_commitment",Now.AddMinutes(1),null,Now));
    }

    [Fact]
    public void Backdated_successor_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                Planned(),"missed_start",Now.AddDays(-2),null,Now));
    }

    [Fact]
    public void Planned_start_must_follow_report_occurrence()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                Commitment(),"plan_start",Now,Now,Now));
    }

    [Theory]
    [InlineData(15,0,true)]
    [InlineData(14,30,false)]
    [InlineData(15,15,false)]
    public void Appointment_must_match_exact_compatible_slot(
        int hour,int minute,bool expected)
    {
        var date=new DateOnly(2026,12,14);

        var need=new StaffingScheduleRequirement(
            "CASE","SVC","AUTH",1,2,30,"home","home",true,
            date.AddDays(-1),date.AddDays(90));

        var preference=new FamilyStaffingPreferences(
            "CASE","SVC","PREF",["home"],["home"],
            [new(DayOfWeek.Monday,new(15,0),new(18,0))],"en");

        var offer=new ReportedStaffingOffer(
            "CASE","SVC","AUTH",1,"SOURCE","PROVIDER","PERSON",
            "home","home",["en"],
            [new(DayOfWeek.Monday,new(15,0),new(15,30))],
            date,Now.AddHours(-1),Now.AddHours(1));

        Assert.Equal(expected,
            StaffingDeliveryRules.MatchesPlannedAppointment(
                need,preference,offer,date,new(hour,minute),Now));
    }
}
