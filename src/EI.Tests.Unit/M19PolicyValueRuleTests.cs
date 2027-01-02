using System.Text.Json;
using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M19PolicyValueRuleTests
{
    private static string Normalize(string activity, string json)
    {
        using var document = JsonDocument.Parse(json);
        return PolicyValueRules.Normalize(activity, document.RootElement);
    }

    private const string Billing = """
        {"eligibleKinds":["service_coordination"],"excludedKinds":["voicemail"],
         "eligibleChannels":["live_phone"],"splitAtLocalMidnight":true,
         "unitBands":[{"minimumMinutes":0,"maximumMinutes":7,"units":0},
                      {"minimumMinutes":8,"maximumMinutes":22,"units":1}]}
        """;

    private const string Transition = """
        {"late_referral_days_before_birthday":45,"late_eligibility_days_before_birthday":90,
         "cpse_eligibility_bands":[
           {"birth_start":"2024-01-01","birth_end":"2024-06-30","eligibility_start":"2027-01-02","eligibility_end":"2027-08-31"},
           {"birth_start":"2024-07-01","birth_end":"2024-12-31","eligibility_start":"2027-07-01","eligibility_end":"2027-12-31"}]}
        """;

    [Theory]
    [InlineData("initial_contact", """{"anchor_is_day_one":true,"calendar_days":2}""")]
    [InlineData("assignment_check", """{"anchor_is_day_one":false,"calendar_days":2}""")]
    [InlineData("nyc_service_start", """{"calendar_days":14,"anchor_is_day_one":false}""")]
    [InlineData("referral_day_45", """{"calendar_days":45,"anchor_is_day_one":true}""")]
    [InlineData("service_coordination_rate", """{"currency":"USD","amountPerUnit":19.09}""")]
    [InlineData("service_coordination_billing", Billing)]
    [InlineData("transition", Transition)]
    [InlineData("papone_external_signing", """{"approved":true,"system":"Synthetic signing"}""")]
    [InlineData("claim_filing_limit", """{"calendar_days":90,"relief_days":30}""")]
    [InlineData("record_retention", """{"case_record_years":6,"billing_record_years":7,"custodian":"Synthetic records office"}""")]
    [InlineData("exposure_reporting", """{"reporting_days":7}""")]
    [InlineData("papone_external_signing", """{"approved":false,"system":"Synthetic signing"}""")]
    public void A_complete_value_keeps_the_shape_that_EISC_reads(string activity, string json)
    {
        using var expected = JsonDocument.Parse(json);
        using var actual = JsonDocument.Parse(Normalize(activity, json));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, actual.RootElement));
    }

    [Fact]
    public void The_optional_eligibility_cutoff_stays_absent()
    {
        var json = Transition.Replace("\"late_eligibility_days_before_birthday\":90,", "");
        Assert.DoesNotContain("late_eligibility", Normalize("transition", json));
    }

    [Theory]
    [InlineData("unknown_activity", """{"calendar_days":2,"anchor_is_day_one":true}""")]
    [InlineData("initial_contact", """{"calendar_days":0,"anchor_is_day_one":true}""")]
    [InlineData("initial_contact", """{"calendar_days":2}""")]
    [InlineData("initial_contact", """{"calendar_days":2,"anchor_is_day_one":true,"extra":1}""")]
    [InlineData("initial_contact", "[]")]
    [InlineData("initial_contact", "null")]
    [InlineData("referral_day_45", """{"calendar_days":44,"anchor_is_day_one":true}""")]
    [InlineData("claim_filing_limit", """{"calendar_days":90}""")]
    [InlineData("record_retention", """{"case_record_years":5,"billing_record_years":6,"custodian":"Synthetic records office"}""")]
    [InlineData("record_retention", """{"case_record_years":6,"billing_record_years":101,"custodian":"Synthetic records office"}""")]
    [InlineData("record_retention", """{"case_record_years":6,"billing_record_years":6,"custodian":" "}""")]
    [InlineData("record_retention", """{"case_record_years":6,"billing_record_years":6}""")]
    [InlineData("exposure_reporting", """{"reporting_days":0}""")]
    [InlineData("exposure_reporting", """{"reporting_days":31}""")]
    [InlineData("exposure_reporting", """{}""")]
    [InlineData("claim_filing_limit", """{"calendar_days":90,"relief_days":0}""")]
    [InlineData("claim_filing_limit", """{"calendar_days":90,"relief_days":30,"anchor_is_day_one":false}""")]
    [InlineData("referral_day_45", """{"calendar_days":45,"anchor_is_day_one":false}""")]
    [InlineData("service_coordination_rate", """{"currency":"EUR","amountPerUnit":19.09}""")]
    [InlineData("service_coordination_rate", """{"currency":"USD","amountPerUnit":19.095}""")]
    [InlineData("service_coordination_rate", """{"currency":"USD","amountPerUnit":-1}""")]
    [InlineData("papone_external_signing", """{"approved":true,"system":"  "}""")]
    public void An_incomplete_or_unreadable_value_is_refused(string activity, string json) =>
        Assert.Throws<ArgumentException>(() => Normalize(activity, json));

    [Theory]
    [InlineData("\"minimumMinutes\":8", "\"minimumMinutes\":7")]
    [InlineData("\"excludedKinds\":[\"voicemail\"]", "\"excludedKinds\":[\"service_coordination\"]")]
    [InlineData("\"live_phone\"", "\"live_phon\"")]
    [InlineData("[\"service_coordination\"]", "[\"service_coordinatoin\"]")]
    [InlineData("[\"service_coordination\"]", "[]")]
    public void Billing_rules_that_cannot_be_calculated_are_refused(string from, string to) =>
        Assert.Throws<ArgumentException>(() => Normalize("service_coordination_billing", Billing.Replace(from, to)));

    [Theory]
    [InlineData("\"birth_start\":\"2024-07-01\"", "\"birth_start\":\"2024-06-30\"")]
    [InlineData("\"birth_end\":\"2024-06-30\"", "\"birth_end\":\"2023-06-30\"")]
    [InlineData("\"eligibility_end\":\"2027-08-31\"", "\"eligibility_end\":\"2026-08-31\"")]
    [InlineData("birthday\":90", "birthday\":45")]
    [InlineData("birthday\":45", "birthday\":0")]
    [InlineData("2027-12-31", "12/31/2027")]
    public void Transition_dates_that_contradict_each_other_are_refused(string from, string to) =>
        Assert.Throws<ArgumentException>(() => Normalize("transition", Transition.Replace(from, to)));
}
