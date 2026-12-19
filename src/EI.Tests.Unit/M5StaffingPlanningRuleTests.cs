using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingPlanningRuleTests
{
    [Theory]
    [InlineData("1x weekly",1)]
    [InlineData("2x weekly",2)]
    [InlineData("5x weekly",5)]
    [InlineData("2147483647x weekly",2147483647)]
    public void Explicit_weekly_frequency_is_preserved(
        string text,int expected)
    {
        Assert.Equal(expected,
            StaffingScheduleRules.ReadWeeklyVisits(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("as authorized")]
    [InlineData("2 visits")]
    [InlineData("twice weekly")]
    [InlineData("2-3x weekly")]
    [InlineData("0x weekly")]
    [InlineData("-1x weekly")]
    [InlineData("02x weekly")]
    [InlineData("2147483648x weekly")]
    [InlineData("2x weekly ")]
    [InlineData(" 2x weekly")]
    [InlineData("2.5x weekly")]
    public void Unknown_frequency_is_not_inferred(string? text)
    {
        Assert.Null(
            StaffingScheduleRules.ReadWeeklyVisits(text));
    }

    [Theory]
    [InlineData(true,true,true,true,true,2,30,"current")]
    [InlineData(false,true,true,true,true,2,30,"case_not_open")]
    [InlineData(true,false,false,true,true,2,30,"authorization_missing")]
    [InlineData(true,true,false,true,true,2,30,"authorization_not_current")]
    [InlineData(true,true,true,false,true,2,30,"plan_review_required")]
    [InlineData(true,true,true,true,false,2,30,"amended_schedule_review_required")]
    [InlineData(true,true,true,true,true,null,30,"schedule_review_required")]
    [InlineData(true,true,true,true,true,0,30,"schedule_review_required")]
    [InlineData(true,true,true,true,true,-1,30,"schedule_review_required")]
    [InlineData(true,true,true,true,true,2,0,"schedule_review_required")]
    [InlineData(true,true,true,true,true,2,-1,"schedule_review_required")]
    [InlineData(true,true,true,true,true,2,1440,"current")]
    [InlineData(true,true,true,true,true,2,1441,"schedule_review_required")]
    public void Authority_must_be_current_and_schedule_bound(
        bool open,bool recorded,bool current,bool plan,
        bool schedule,int? visits,int duration,string expected)
    {
        Assert.Equal(expected,
            StaffingScheduleRules.AuthorityStatus(
                open,recorded,current,plan,schedule,
                visits,duration));
    }
}
