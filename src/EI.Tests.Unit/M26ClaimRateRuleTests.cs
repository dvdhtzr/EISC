using System.Text.Json;
using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

// Rates for evaluations and visits, and the 4% modifier (design page 12). The values are invented.
public sealed class M26ClaimRateRuleTests
{
    private const string Evaluation = """{"currency":"USD","coreAmount":517.52,"supplementalAmount":310.5}""";

    private const string Visits = """
        {"currency":"USD","visits":[
          {"discipline":"speech","mode":"home","amountPerVisit":83.78,"caregiverLogRequired":true},
          {"discipline":"speech","mode":"telehealth","amountPerVisit":70,"caregiverLogRequired":false}]}
        """;

    private const string Modifier = """
        {"percent":4,"zipCodes":["10451","10452"],"activities":["core_evaluation","speech"],"modes":["home","community"]}
        """;

    private static string Normalize(string activity, string json)
    {
        using var document = JsonDocument.Parse(json);
        return PolicyValueRules.Normalize(activity, document.RootElement);
    }

    private static T Read<T>(string activity, string json) =>
        ClaimRateRules.Read<T>(Normalize(activity, json));

    [Theory]
    [InlineData("evaluation_rate", Evaluation)]
    [InlineData("direct_service_rate", Visits)]
    [InlineData("rate_modifier", Modifier)]
    public void A_complete_value_keeps_the_shape_that_EISC_reads(string activity, string json)
    {
        using var expected = JsonDocument.Parse(json);
        using var actual = JsonDocument.Parse(Normalize(activity, json));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, actual.RootElement));
    }

    [Theory]
    [InlineData("evaluation_rate", """{"currency":"EUR","coreAmount":517.52,"supplementalAmount":310.5}""")]
    [InlineData("evaluation_rate", """{"currency":"USD","coreAmount":517.525,"supplementalAmount":310.5}""")]
    [InlineData("evaluation_rate", """{"currency":"USD","coreAmount":0,"supplementalAmount":310.5}""")]
    [InlineData("evaluation_rate", """{"currency":"USD","coreAmount":517.52}""")]
    [InlineData("direct_service_rate", """{"currency":"USD","visits":[]}""")]
    [InlineData("direct_service_rate", """{"currency":"USD","visits":[{"discipline":"service_coordination","mode":"home","amountPerVisit":1,"caregiverLogRequired":false}]}""")]
    [InlineData("direct_service_rate", """{"currency":"USD","visits":[{"discipline":"speech","mode":"moon","amountPerVisit":1,"caregiverLogRequired":false}]}""")]
    [InlineData("direct_service_rate", """{"currency":"USD","visits":[{"discipline":"speech","mode":"home","amountPerVisit":1.001,"caregiverLogRequired":false}]}""")]
    [InlineData("direct_service_rate", """{"currency":"USD","visits":[{"discipline":"speech","mode":"home","amountPerVisit":1,"caregiverLogRequired":false},{"discipline":"speech","mode":"home","amountPerVisit":2,"caregiverLogRequired":false}]}""")]
    [InlineData("rate_modifier", """{"percent":4,"zipCodes":["10451"],"activities":["service_coordination"],"modes":["home"]}""")]
    [InlineData("rate_modifier", """{"percent":4,"zipCodes":["10451"],"activities":["speech"],"modes":["telehealth"]}""")]
    [InlineData("rate_modifier", """{"percent":4,"zipCodes":["1045"],"activities":["speech"],"modes":["home"]}""")]
    [InlineData("rate_modifier", """{"percent":4,"zipCodes":["10451","10451"],"activities":["speech"],"modes":["home"]}""")]
    [InlineData("rate_modifier", """{"percent":4,"zipCodes":[],"activities":["speech"],"modes":["home"]}""")]
    [InlineData("rate_modifier", """{"percent":0,"zipCodes":["10451"],"activities":["speech"],"modes":["home"]}""")]
    [InlineData("rate_modifier", """{"percent":26,"zipCodes":["10451"],"activities":["speech"],"modes":["home"]}""")]
    [InlineData("rate_modifier", """{"percent":4.001,"zipCodes":["10451"],"activities":["speech"],"modes":["home"]}""")]
    public void An_unusable_value_is_refused(string activity, string json) =>
        Assert.Throws<ArgumentException>(() => Normalize(activity, json));

    [Theory]
    [InlineData(EvaluationKind.Core, "517.52")]
    [InlineData(EvaluationKind.Supplemental, "310.50")]
    public void An_evaluation_has_one_amount_however_many_visits_it_took(EvaluationKind kind, string amount) =>
        Assert.Equal(decimal.Parse(amount), ClaimRateRules.EvaluationAmount(Read<EvaluationRateTerms>("evaluation_rate", Evaluation), kind));

    [Fact]
    public void A_visit_takes_the_rate_of_its_discipline_and_mode()
    {
        var rates = Read<DirectServiceRateTerms>("direct_service_rate", Visits);

        var home = ClaimRateRules.VisitRate(rates, "speech", "home");
        Assert.Equal(83.78m, home!.AmountPerVisit);
        Assert.True(home.CaregiverLogRequired);
        Assert.False(ClaimRateRules.VisitRate(rates, "speech", "telehealth")!.CaregiverLogRequired);
        Assert.Null(ClaimRateRules.VisitRate(rates, "speech", "community"));
        Assert.Null(ClaimRateRules.VisitRate(rates, "physical_therapy", "home"));
    }

    [Theory]
    [InlineData("speech", "home", "10451", true)]
    [InlineData("speech", "community", "10452", true)]
    [InlineData("core_evaluation", "home", "10451", true)]
    [InlineData("speech", "home", "10001", false)]
    [InlineData("speech", "telehealth", "10451", false)]
    [InlineData("speech", "facility", "10451", false)]
    [InlineData("physical_therapy", "home", "10451", false)]
    [InlineData("supplemental_evaluation", "home", "10451", false)]
    [InlineData("service_coordination", "home", "10451", false)]
    [InlineData("speech", "home", null, false)]
    [InlineData("speech", "home", "10451-1234", true)]
    public void The_modifier_applies_only_to_a_listed_activity_mode_and_ZIP_code(
        string activity, string mode, string? zip, bool applies) =>
        Assert.Equal(applies, ClaimRateRules.ModifierApplies(Read<RateModifierTerms>("rate_modifier", Modifier), activity, mode, zip));

    [Fact]
    public void Without_an_approved_modifier_nothing_is_added() =>
        Assert.False(ClaimRateRules.ModifierApplies(null, "speech", "home", "10451"));

    [Theory]
    [InlineData("83.78", "4", "87.13")]
    [InlineData("517.52", "4", "538.22")]
    [InlineData("10.00", "2.5", "10.25")]
    [InlineData("0.13", "4", "0.14")]
    public void The_modifier_raises_the_amount_by_its_percentage_to_the_cent(string amount, string percent, string expected) =>
        Assert.Equal(decimal.Parse(expected), ClaimRateRules.WithModifier(decimal.Parse(amount), decimal.Parse(percent)));
}
