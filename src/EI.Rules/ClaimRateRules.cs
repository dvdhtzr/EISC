using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Rules;

public enum EvaluationKind
{
    Core,
    Supplemental
}

// One amount for an evaluation, however many visits it took (design page 14).
public sealed record EvaluationRateTerms
{
    public required string Currency { get; init; }
    public required decimal CoreAmount { get; init; }
    public required decimal SupplementalAmount { get; init; }
}

public sealed record DirectServiceVisitRate
{
    public required string Discipline { get; init; }
    public required string Mode { get; init; }
    public required decimal AmountPerVisit { get; init; }
    public required bool CaregiverLogRequired { get; init; }
}

// A rate for each discipline and way of delivery.
public sealed record DirectServiceRateTerms
{
    public required string Currency { get; init; }
    public required DirectServiceVisitRate[] Visits { get; init; }
}

// The modifier for listed residential ZIP codes and delivery conditions (design page 12). It never lists coordination.
public sealed record RateModifierTerms
{
    public required decimal Percent { get; init; }
    public required string[] ZipCodes { get; init; }
    public required string[] Activities { get; init; }
    public required string[] Modes { get; init; }
}

/// <summary>
/// Picks the rate of an evaluation or a visit and decides whether the modifier applies.
/// </summary>
public static class ClaimRateRules
{
    public static readonly string[] Disciplines =
        ["speech", "special_instruction", "physical_therapy", "occupational_therapy"];

    public static readonly string[] Modes = ["home", "community", "facility", "telehealth"];

    // The modifier is tied to delivery in person, so telehealth is never eligible.
    public static readonly string[] ModifierModes = ["home", "community", "facility"];

    public static readonly string[] ModifierActivities =
        ["core_evaluation", "supplemental_evaluation", .. Disciplines];

    private static readonly JsonSerializerOptions Camel = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Camel) ?? throw new ArgumentException("Rate value cannot be read.");

    public static bool IsValid(EvaluationRateTerms terms) =>
        terms.Currency == "USD" && IsAmount(terms.CoreAmount) && IsAmount(terms.SupplementalAmount);

    public static bool IsValid(DirectServiceRateTerms terms) =>
        terms.Currency == "USD" && terms.Visits is { Length: > 0 and <= 40 } &&
        terms.Visits.All(v => v is not null && Disciplines.Contains(v.Discipline) && Modes.Contains(v.Mode) &&
            IsAmount(v.AmountPerVisit)) &&
        terms.Visits.Select(v => (v.Discipline, v.Mode)).Distinct().Count() == terms.Visits.Length;

    public static bool IsValid(RateModifierTerms terms) =>
        terms.Percent is > 0 and <= 25 && decimal.Round(terms.Percent, 2) == terms.Percent &&
        IsList(terms.ZipCodes, 500, zip => zip is { Length: 5 } && zip.All(char.IsAsciiDigit)) &&
        IsList(terms.Activities, ModifierActivities.Length, ModifierActivities.Contains) &&
        IsList(terms.Modes, ModifierModes.Length, ModifierModes.Contains);

    public static decimal EvaluationAmount(EvaluationRateTerms terms, EvaluationKind kind) =>
        kind == EvaluationKind.Core ? terms.CoreAmount : terms.SupplementalAmount;

    public static DirectServiceVisitRate? VisitRate(DirectServiceRateTerms terms, string discipline, string mode) =>
        terms.Visits.SingleOrDefault(v => v.Discipline == discipline && v.Mode == mode);

    /// <summary>
    /// The activity is a discipline or an evaluation kind, the mode is how it was delivered and the ZIP code is the
    /// child's residence on the day of service. Coordination never qualifies.
    /// </summary>
    public static bool ModifierApplies(RateModifierTerms? terms, string activity, string mode, string? zip) =>
        terms is not null && ModifierActivities.Contains(activity) && terms.Activities.Contains(activity) &&
        ModifierModes.Contains(mode) && terms.Modes.Contains(mode) &&
        zip is { Length: >= 5 } && terms.ZipCodes.Contains(zip[..5]);

    public static decimal WithModifier(decimal amount, decimal percent) =>
        decimal.Round(amount * (100 + percent) / 100, 2, MidpointRounding.AwayFromZero);

    private static bool IsAmount(decimal amount) =>
        amount is > 0 and <= 100_000 && decimal.Round(amount, 2) == amount;

    private static bool IsList(string[]? values, int most, Func<string, bool> isValid) =>
        values is not null && values.Length > 0 && values.Length <= most && values.All(v => v is not null && isValid(v)) &&
        values.Distinct(StringComparer.Ordinal).Count() == values.Length;
}
