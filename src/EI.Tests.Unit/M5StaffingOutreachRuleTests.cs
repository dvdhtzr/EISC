using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5StaffingOutreachRuleTests
{
    private static readonly DateTimeOffset Now=
        new(2026,12,14,20,0,0,TimeSpan.Zero);

    private static StaffingOutreachBody Valid() =>
        new("STAFFER","phone",
            "SYNTHETIC-RECIPIENT-APPROVAL",
            "SYNTHETIC-CHANNEL-APPROVAL",
            "generic_capacity_only",true,true,
            "reported_capacity_lead",Now,
            "Synthetic general capacity response.");

    [Fact]
    public void Generic_capacity_report_is_valid()
    {
        StaffingOutreachRules.Validate(Valid(),Now);

        Assert.True(StaffingOutreachRules.IsCapacityLead(
            Valid().Outcome));

        Assert.False(StaffingOutreachRules.IsCapacityLead(
            "reported_no_response"));

        Assert.False(StaffingOutreachRules.IsCapacityLead(
            "planned"));
    }

    [Fact]
    public void Recipient_approval_reference_is_required()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with { RecipientApprovalReference="" },Now));
    }

    [Fact]
    public void Channel_approval_reference_is_required()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with { ChannelApprovalReference="" },Now));
    }

    [Fact]
    public void Approval_confirmation_is_required()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with {
                    RecipientAndChannelConfirmed=false
                },Now));
    }

    [Fact]
    public void Identifying_disclosure_is_not_supported()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with {
                    DisclosureBasis="identifying_information"
                },Now));

        Assert.Throws<InvalidOperationException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with {
                    NoIdentifyingInformationConfirmed=false
                },Now));
    }

    [Fact]
    public void Unapproved_channel_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with { Channel="personal_messaging" },Now));
    }

    [Fact]
    public void Outreach_is_not_delivery_or_provider_acceptance()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with { Outcome="provider_commitment" },Now));

        Assert.Throws<ArgumentException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with { Outcome="verified_delivery" },Now));
    }

    [Fact]
    public void Future_occurrence_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            StaffingOutreachRules.Validate(
                Valid() with { ReportedAt=Now.AddSeconds(1) },Now));
    }

    [Fact]
    public void Inquiry_has_no_case_specific_substitutions()
    {
        Assert.Equal(
            "Are you currently accepting new referrals? " +
            "Please confirm general availability through your approved intake channel.",
            StaffingOutreachRules.GenericInquiry);

        Assert.DoesNotContain(
            "SYNTHETIC",StaffingOutreachRules.GenericInquiry);
    }

    [Fact]
    public void Current_authorized_search_is_required()
    {
        Assert.True(StaffingOutreachRules.CanRecord(
            true,true,true,false,false,false));

        Assert.False(StaffingOutreachRules.CanRecord(
            false,true,true,false,false,false));

        Assert.False(StaffingOutreachRules.CanRecord(
            true,false,true,false,false,false));

        Assert.False(StaffingOutreachRules.CanRecord(
            true,true,false,false,false,false));

        Assert.False(StaffingOutreachRules.CanRecord(
            true,true,true,false,false,true));
    }

    [Fact]
    public void Established_service_requires_replacement_search()
    {
        Assert.False(StaffingOutreachRules.CanRecord(
            true,true,true,true,false,false));

        Assert.True(StaffingOutreachRules.CanRecord(
            true,true,true,true,true,false));
    }
}
