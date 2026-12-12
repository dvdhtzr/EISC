using System.Text.Json;
using EI.Domain;

namespace EI.Rules;

public sealed record DeadlineResult(
    string Activity,
    DateOnly Anchor,
    DateOnly Due,
    string PolicyId,
    int PolicyVersion,
    string SourceDocumentId,
    string SourceSection);

public sealed record DualClockResult(
    DeadlineResult NycExpectation,
    DeadlineResult StateOutsideLimit,
    DateOnly EarliestAction);

public static class CalendarRules
{
    // The offset and counting convention are explicitly supplied
    // by the effective policy snapshot, not inferred by the model.
    public static DeadlineResult Evaluate(
        DateOnly anchor,
        DateOnly policyDate,
        PolicyRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (!rule.AppliesOn(policyDate))
            throw new ArgumentException(
                "Policy not effective on the evaluation date.",
                nameof(rule));

        using var json = JsonDocument.Parse(rule.RuleJson);

        var root = json.RootElement;

        var days = root.GetProperty("calendar_days").GetInt32();
        var inclusive = root.GetProperty("anchor_is_day_one")
            .GetBoolean();

        if (days <= 0)
            throw new ArgumentException(
                "Calendar day count must be positive.",
                nameof(rule));

        var offset = inclusive ? days - 1 : days;

        return new DeadlineResult(
            rule.Activity,
            anchor,
            anchor.AddDays(offset),
            rule.Id,
            rule.Version,
            rule.SourceDocumentId,
            rule.Section);
    }

    public static IReadOnlyList<DeadlineResult> ReferralSchedule(
        CaseSnapshot snapshot,
        DateOnly policyDate,
        PolicyRule contact,
        PolicyRule initialAppointment,
        PolicyRule evaluationPacket)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var rules = new[] { contact, initialAppointment, evaluationPacket };

        var activities = new[]
        {
            "initial_contact",
            "initial_appointment",
            "mde_packet"
        };

        for (var i = 0; i < rules.Length; i++)
        {
            if (rules[i].Activity != activities[i] ||
                rules[i].Stamp.AgencyId != snapshot.Case.Stamp.AgencyId)
                throw new ArgumentException(
                    "Referral policy activity or agency mismatch.");
        }

        return Array.AsReadOnly(
            rules.Select(r => Evaluate(
                snapshot.Case.ReferralDate, policyDate, r)).ToArray());
    }

    public static DualClockResult ServiceStart(
        DateOnly nycAnchor,
        PolicyRule nycPolicy,
        DateOnly stateAnchor,
        PolicyRule statePolicy,
        DateOnly policyDate)
    {
        if (nycPolicy.Activity != "nyc_service_start" ||
            statePolicy.Activity != "state_service_start" ||
            nycPolicy.Stamp.AgencyId != statePolicy.Stamp.AgencyId)
            throw new ArgumentException(
                "Service-start policy activity or agency mismatch.");

        var nyc = Evaluate(nycAnchor, policyDate, nycPolicy);
        var state = Evaluate(stateAnchor, policyDate, statePolicy);

        return new DualClockResult(
            nyc,
            state,
            nyc.Due <= state.Due ? nyc.Due : state.Due);
    }
}
