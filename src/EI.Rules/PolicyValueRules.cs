using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Rules;

/// <summary>
/// Checks a proposed policy value and returns it in the exact shape that the
/// deadline, transition, billing and signing rules read.
/// </summary>
public static class PolicyValueRules
{
    private static readonly string[] DeadlineActivities =
    [
        "assignment_check", "initial_contact", "initial_appointment", "mde_packet", "referral_day_45",
        "nyc_service_start", "state_service_start"
    ];

    private static readonly string[] ActivityKinds =
    [
        "service_coordination", "staffing_call", "contact_attempt", "voicemail", "written_update", "filing"
    ];

    private static readonly string[] ActivityChannels = ["live_phone", "in_person"];

    private static readonly JsonSerializerOptions Snake = Options(JsonNamingPolicy.SnakeCaseLower);
    private static readonly JsonSerializerOptions Camel = Options(JsonNamingPolicy.CamelCase);

    private sealed record Deadline
    {
        public required int CalendarDays { get; init; }
        public required bool AnchorIsDayOne { get; init; }
    }

    private sealed record Transition
    {
        public required int LateReferralDaysBeforeBirthday { get; init; }
        public int? LateEligibilityDaysBeforeBirthday { get; init; }
        public required Band[] CpseEligibilityBands { get; init; }
    }

    private sealed record Band
    {
        public required string BirthStart { get; init; }
        public required string BirthEnd { get; init; }
        public required string EligibilityStart { get; init; }
        public required string EligibilityEnd { get; init; }
    }

    // The filing limit of a claim: days after the service day, and after the payer's acknowledgment of relief.
    private sealed record FilingLimit
    {
        public required int CalendarDays { get; init; }
        public required int ReliefDays { get; init; }
    }

    // How long records are kept after the last service day. New York requires at least six years (10 NYCRR 69-4.26).
    private sealed record Retention
    {
        public required int CaseRecordYears { get; init; }
        public required int BillingRecordYears { get; init; }
        public required string Custodian { get; init; }
    }

    // Days to report an exposure after it was discovered. NYC expects one week.
    private sealed record ExposureReporting
    {
        public required int ReportingDays { get; init; }
    }

    private sealed record Signing
    {
        public required bool Approved { get; init; }
        public required string System { get; init; }
    }

    public static string Normalize(string activity, JsonElement value)
    {
        try
        {
            return activity switch
            {
                _ when DeadlineActivities.Contains(activity, StringComparer.Ordinal) =>
                    Write<Deadline>(value, Snake, x => x.CalendarDays is > 0 and <= 3660 &&
                        // EISC knows this deadline by its number. Only its source and dates vary.
                        (activity != "referral_day_45" || x is { CalendarDays: 45, AnchorIsDayOne: true })),
                "transition" => Write<Transition>(value, Snake, IsReadable),
                "service_coordination_billing" => Write<BillingPolicyTerms>(value, Camel, x =>
                    BillingCalculationRules.ValidTerms(x) &&
                    x.EligibleKinds.Concat(x.ExcludedKinds).All(ActivityKinds.Contains) &&
                    x.EligibleChannels.All(ActivityChannels.Contains)),
                "service_coordination_rate" => Write<BillingRateTerms>(value, Camel, x =>
                    x.Currency == "USD" && x.AmountPerUnit is >= 0 and <= 100_000 &&
                    decimal.Round(x.AmountPerUnit, 2) == x.AmountPerUnit),
                "evaluation_rate" => Write<EvaluationRateTerms>(value, Camel, ClaimRateRules.IsValid),
                "direct_service_rate" => Write<DirectServiceRateTerms>(value, Camel, ClaimRateRules.IsValid),
                "rate_modifier" => Write<RateModifierTerms>(value, Camel, ClaimRateRules.IsValid),
                "claim_filing_limit" => Write<FilingLimit>(value, Snake, x =>
                    x.CalendarDays is > 0 and <= 3660 && x.ReliefDays is > 0 and <= 3660),
                "record_retention" => Write<Retention>(value, Snake, x =>
                    x.CaseRecordYears is >= 6 and <= 100 && x.BillingRecordYears is >= 6 and <= 100 &&
                    x.Custodian is { Length: > 0 and <= 200 } && x.Custodian.Trim() == x.Custodian),
                "exposure_reporting" => Write<ExposureReporting>(value, Snake, x => x.ReportingDays is >= 1 and <= 30),
                "papone_external_signing" => Write<Signing>(value, Snake, x =>
                    x.System is not null && x.System.Length is > 0 and <= 200 && x.System.Trim() == x.System),
                _ => throw Invalid()
            };
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        {
            throw Invalid();
        }
    }

    private static bool IsReadable(Transition value)
    {
        if (value.LateReferralDaysBeforeBirthday is <= 0 or > 1096 ||
            value.LateEligibilityDaysBeforeBirthday is { } wider &&
                (wider <= value.LateReferralDaysBeforeBirthday || wider > 1096) ||
            value.CpseEligibilityBands is not { Length: > 0 and <= 40 })
            return false;

        DateOnly? previousEnd = null;
        foreach (var band in value.CpseEligibilityBands.OrderBy(b => b.BirthStart, StringComparer.Ordinal))
        {
            var birthStart = Day(band.BirthStart);
            if (birthStart > Day(band.BirthEnd) || birthStart <= previousEnd ||
                Day(band.EligibilityStart) > Day(band.EligibilityEnd))
                return false;
            previousEnd = Day(band.BirthEnd);
        }
        return true;
    }

    private static DateOnly Day(string value) =>
        DateOnly.ParseExact(value ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Write<T>(JsonElement value, JsonSerializerOptions options, Func<T, bool> isValid)
        where T : class
    {
        if (value.ValueKind != JsonValueKind.Object || value.Deserialize<T>(options) is not { } parsed || !isValid(parsed))
            throw Invalid();
        return JsonSerializer.Serialize(parsed, options);
    }

    private static ArgumentException Invalid() => new("Policy value cannot be used.");

    private static JsonSerializerOptions Options(JsonNamingPolicy naming) => new()
    {
        PropertyNamingPolicy = naming,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
