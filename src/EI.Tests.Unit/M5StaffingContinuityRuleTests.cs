using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingContinuityRuleTests
{
    private static readonly DateTimeOffset Now=
        new(2026,12,14,20,0,0,TimeSpan.Zero);

    [Fact]
    public void Legacy_service_interruption_is_a_report()
    {
        var result=StaffingDeliveryRules.Advance(
            null,"interruption",Now,null,Now);

        Assert.Equal("interruption_reported",result.State);
        Assert.Null(result.PlannedStart);
    }

    [Fact]
    public void Duplicate_interruption_requires_resolution()
    {
        var prior=new StaffingDeliveryState(
            "interruption_reported",Now.AddDays(-1),null);

        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                prior,"interruption",Now,null,Now));
    }

    [Theory]
    [InlineData("interruption_reported")]
    [InlineData("provider_departure_reported")]
    public void Resumption_is_not_independent_verification(string state)
    {
        var prior=new StaffingDeliveryState(
            state,Now.AddDays(-1),null);

        var result=StaffingDeliveryRules.Advance(
            prior,"reported_resume",Now,null,Now);

        Assert.Equal("reported_resume_unverified",result.State);
    }

    [Fact]
    public void Resumption_requires_a_prior_disruption()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                null,"reported_resume",Now,null,Now));
    }

    [Fact]
    public void Recurrent_interruption_retains_separate_history()
    {
        var prior=new StaffingDeliveryState(
            "reported_resume_unverified",Now.AddDays(-1),null);

        var result=StaffingDeliveryRules.Advance(
            prior,"interruption",Now,null,Now);

        Assert.Equal("reported_resume_unverified",prior.State);
        Assert.Equal("interruption_reported",result.State);
    }

    [Theory]
    [InlineData("provider_commitment_reported")]
    [InlineData("start_planned")]
    [InlineData("start_reported_unverified")]
    public void Departure_retains_prior_appointment(string state)
    {
        var appointment=Now.AddDays(-1);
        var prior=new StaffingDeliveryState(
            state,Now.AddDays(-2),appointment);

        var result=StaffingDeliveryRules.Advance(
            prior,"provider_departure",Now,null,Now);

        Assert.Equal("provider_departure_reported",result.State);
        Assert.Equal(appointment,result.PlannedStart);
    }

    [Fact]
    public void Departed_provider_cannot_replan_same_commitment()
    {
        var prior=new StaffingDeliveryState(
            "provider_departure_reported",Now.AddDays(-1),null);

        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                prior,"plan_start",Now,Now.AddDays(1),Now));
    }

    [Fact]
    public void Repeated_departure_is_not_a_successor()
    {
        var prior=new StaffingDeliveryState(
            "provider_departure_reported",Now.AddDays(-1),null);

        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                prior,"provider_departure",Now,null,Now));
    }

    [Fact]
    public void Service_interruption_cannot_invent_appointment()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingDeliveryRules.Advance(
                null,"interruption",Now,Now.AddDays(1),Now));
    }
}
