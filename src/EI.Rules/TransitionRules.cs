using System.Text.Json.Serialization;
using EI.Domain;

namespace EI.Rules;

public sealed record CpseEligibilityBand(
    DateWindow BirthDates,
    DateWindow EligibilityDates);

public sealed record TransitionSchedule(
    DateWindow CpseEligibility,
    DateWindow FederalWindow,
    DateOnly NewYorkGuidanceDate,
    DateOnly LateReferralCutoff,
    bool LateReferral,
    string PolicyId,
    int PolicyVersion,
    string SourceDocumentId,
    string SourceSection)
{
    // Used in process only. The published M4 tool contract is unchanged.
    [JsonIgnore]
    public DateOnly? LateEligibilityCutoff { get; init; }

    [JsonIgnore]
    public bool LateEligibility { get; init; }

    // The earlier of potential CPSE eligibility and the third birthday
    // governs the notification and conference deadline.
    [JsonIgnore]
    public DateOnly NotificationDeadline =>
        CpseEligibility.Start.AddDays(-90) < FederalWindow.End
            ? CpseEligibility.Start.AddDays(-90)
            : FederalWindow.End;
}

public sealed record WrittenOptOut(
    string AgencyId,
    string CaseId,
    DateTimeOffset ReceivedAt,
    string? SourceBlobId,
    bool WrittenEvidenceVerified);

public enum TransitionWorkKind
{
    CpseNotification,
    FamilyPlanning,
    EligibilityReview,
    Other
}

public sealed record TransitionWork(
    string Id,
    TransitionWorkKind Kind);

public sealed record TransitionDecision(
    bool NotificationAllowed,
    string Reason,
    IReadOnlyList<TransitionWork> ContinuingWork,
    IReadOnlyList<TransitionWork> BlockedWork);

public static class TransitionRules
{
    public static TransitionSchedule Schedule(
        CaseRecord caseRecord,
        DateOnly birthDate,
        DateOnly policyDate,
        PolicyRule policy)
    {
        ArgumentNullException.ThrowIfNull(caseRecord);
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.Activity != "transition" ||
            policy.Stamp.AgencyId != caseRecord.Stamp.AgencyId ||
            !policy.AppliesOn(policyDate))
            throw new ArgumentException(
                "Transition policy not applicable.");

        using var document =
            System.Text.Json.JsonDocument.Parse(policy.RuleJson);

        var root = document.RootElement;

        var lateReferralDaysBeforeBirthday = root
            .GetProperty("late_referral_days_before_birthday")
            .GetInt32();

        // Optional: a second, wider window for eligibility found after the
        // ordinary cutoff but before the late-referral pathway applies.
        int? lateEligibilityDaysBeforeBirthday = root.TryGetProperty(
            "late_eligibility_days_before_birthday", out var lateEligibility)
                ? lateEligibility.GetInt32()
                : null;

        static DateOnly ReadDay(
            System.Text.Json.JsonElement band,
            string property) =>
            DateOnly.ParseExact(
                band.GetProperty(property).GetString()!,
                "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture);

        var bands = root.GetProperty("cpse_eligibility_bands")
            .EnumerateArray()
            .Select(b => new CpseEligibilityBand(
                new DateWindow(
                    ReadDay(b, "birth_start"),
                    ReadDay(b, "birth_end")),
                new DateWindow(
                    ReadDay(b, "eligibility_start"),
                    ReadDay(b, "eligibility_end"))))
            .ToArray();

        if (lateReferralDaysBeforeBirthday <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(lateReferralDaysBeforeBirthday));

        if (lateEligibilityDaysBeforeBirthday <= lateReferralDaysBeforeBirthday)
            throw new ArgumentOutOfRangeException(
                nameof(lateEligibilityDaysBeforeBirthday));

        var matches = bands
            .Where(b => b.BirthDates.Contains(birthDate))
            .ToArray();

        if (matches.Length != 1)
            throw new ArgumentException(
                "Exactly one CPSE eligibility band is required.");

        var birthday = birthDate.AddYears(3);
        var cutoff = birthday.AddDays(
            -lateReferralDaysBeforeBirthday);
        DateOnly? eligibilityCutoff = lateEligibilityDaysBeforeBirthday is { } days
            ? birthday.AddDays(-days)
            : null;

        // Distinct clocks: do not collapse NY guidance into
        // the federal window, or CPSE eligibility into either.
        return new TransitionSchedule(
            matches[0].EligibilityDates,
            new DateWindow(
                birthday.AddMonths(-9),
                birthday.AddDays(-90)),
            birthday.AddDays(-120),
            cutoff,
            caseRecord.ReferralDate > cutoff,
            policy.Id,
            policy.Version,
            policy.SourceDocumentId,
            policy.Section)
        {
            LateEligibilityCutoff = eligibilityCutoff,
            LateEligibility = caseRecord.ReferralDate <= cutoff &&
                caseRecord.ReferralDate > eligibilityCutoff
        };
    }

    public static TransitionDecision EvaluateNotification(
        CaseRecord caseRecord,
        DateTimeOffset asOf,
        IEnumerable<WrittenOptOut> optOuts,
        IEnumerable<TransitionWork> work)
    {
        ArgumentNullException.ThrowIfNull(caseRecord);
        ArgumentNullException.ThrowIfNull(optOuts);
        ArgumentNullException.ThrowIfNull(work);

        var records = optOuts.ToArray();
        var tasks = work.ToArray();

        if (records.Any(o =>
            o.AgencyId != caseRecord.Stamp.AgencyId ||
            o.CaseId != caseRecord.Id))
            throw new ArgumentException(
                "Cross-case or cross-agency opt-out.");

        var effective = records.Where(
            o => o.ReceivedAt <= asOf).ToArray();

        var verified = effective.Any(o =>
            o.WrittenEvidenceVerified &&
            !string.IsNullOrWhiteSpace(o.SourceBlobId));

        var block = effective.Length != 0;

        var blocked = tasks.Where(t =>
            block && t.Kind == TransitionWorkKind.CpseNotification)
            .ToArray();

        var continuing = tasks.Where(t =>
            !block || t.Kind != TransitionWorkKind.CpseNotification)
            .ToArray();

        return new TransitionDecision(
            !block,
            verified
                ? "written_opt_out"
                : block
                    ? "opt_out_evidence_pending"
                    : "no_effective_opt_out",
            Array.AsReadOnly(continuing),
            Array.AsReadOnly(blocked));
    }
}
