using System.Text.Json;
using EI.Domain;
using EI.Shared;

namespace EI.Rules;

public sealed record BillingUnitBand(
    int MinimumMinutes,
    int MaximumMinutes,
    int Units);

public sealed record BillingPolicyTerms
{
    public required string[] EligibleKinds { get; init; }
    public required string[] ExcludedKinds { get; init; }
    public required string[] EligibleChannels { get; init; }
    public required BillingUnitBand[] UnitBands { get; init; }
    public required bool SplitAtLocalMidnight { get; init; }
}

public sealed record BillingRateTerms
{
    public required string Currency { get; init; }
    public required decimal AmountPerUnit { get; init; }
}

public sealed record BillingAllocation(
    string AgencyId,
    string CaseId,
    string EventId,
    int Numerator,
    int Denominator,
    string EvidenceId,
    bool Verified);

public sealed record BillingDuplicateResolution(
    string AgencyId,
    string CaseId,
    string DuplicateEventId,
    string CanonicalEventId,
    string EvidenceId,
    bool Verified);

public sealed record BillingEventTrace(
    string EventId,
    string Disposition,
    decimal ObservedMinutes,
    decimal CountedMinutes);

public sealed record BillingDayCalculation(
    string AgencyId,
    string CaseId,
    string ChildId,
    DateOnly LocalDay,
    string Activity,
    string IanaTimeZone,
    DateTimeOffset KnownAsOf,
    CaseSnapshot SourceSnapshot,
    PolicyRule PolicySnapshot,
    PolicyRule RateSnapshot,
    IReadOnlyList<VerifiedIntervalEvidence> Verification,
    IReadOnlyList<BillingAllocation> Allocations,
    IReadOnlyList<BillingDuplicateResolution> DuplicateResolutions,
    IReadOnlyList<BillingEventTrace> Trace,
    IReadOnlyList<IntervalHold> Holds,
    decimal ComputedMinutes,
    decimal CountedMinutes,
    int? Units,
    decimal? Amount)
{
    public bool OnHold => Holds.Count != 0;
}

public static class BillingCalculationRules
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public static BillingDayCalculation Calculate(
        Agency agency,
        CaseSnapshot snapshot,
        DateOnly localDay,
        DateTimeOffset knownAsOf,
        PolicyRule policy,
        PolicyRule rate,
        IEnumerable<VerifiedIntervalEvidence> verification,
        IEnumerable<BillingAllocation> allocations,
        IEnumerable<BillingDuplicateResolution> duplicateResolutions,
        string activity = "service_coordination",
        string? policyActivity = null,
        string? rateActivity = null)
    {
        ArgumentNullException.ThrowIfNull(agency);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(rate);
        ArgumentNullException.ThrowIfNull(verification);
        ArgumentNullException.ThrowIfNull(allocations);
        ArgumentNullException.ThrowIfNull(duplicateResolutions);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity);

        policyActivity ??= activity + "_billing";
        rateActivity ??= activity + "_rate";

        var c = snapshot.Case;
        var evidence = verification.ToArray();
        var shares = allocations.ToArray();
        var duplicates = duplicateResolutions.ToArray();

        if (agency.Id != c.Stamp.AgencyId ||
            policy.Stamp.AgencyId != agency.Id ||
            rate.Stamp.AgencyId != agency.Id ||
            evidence.Any(e => e.AgencyId != agency.Id ||
                              e.CaseId != c.Id) ||
            shares.Any(e => e.AgencyId != agency.Id ||
                            e.CaseId != c.Id) ||
            duplicates.Any(e => e.AgencyId != agency.Id ||
                                e.CaseId != c.Id))
            throw new ArgumentException(
                "Cross-case or cross-agency billing input.");

        var holds = new List<IntervalHold>();
        var trace = new List<BillingEventTrace>();

        decimal computed = 0;
        decimal counted = 0;

        void Hold(string id, string reason) =>
            holds.Add(new IntervalHold(id, reason));

        BillingDayCalculation Finish(
            int? units = null,
            decimal? amount = null) =>
            new(
                agency.Id,
                c.Id,
                c.ChildId,
                localDay,
                activity,
                agency.IanaTimeZone,
                knownAsOf.ToUniversalTime(),
                snapshot,
                policy,
                rate,
                Array.AsReadOnly(evidence),
                Array.AsReadOnly(shares),
                Array.AsReadOnly(duplicates),
                Array.AsReadOnly(trace
                    .OrderBy(t => t.EventId,
                        StringComparer.Ordinal).ToArray()),
                Array.AsReadOnly(holds.Distinct()
                    .OrderBy(h => h.EventId,
                        StringComparer.Ordinal)
                    .ThenBy(h => h.Reason,
                        StringComparer.Ordinal).ToArray()),
                computed,
                counted,
                holds.Count == 0 ? units : null,
                holds.Count == 0 ? amount : null);

        if (policy.Activity != policyActivity ||
            rate.Activity != rateActivity ||
            policy.Jurisdiction != rate.Jurisdiction ||
            !policy.AppliesOn(localDay) ||
            !rate.AppliesOn(localDay) ||
            policy.Stamp.CreatedAt > knownAsOf ||
            rate.Stamp.CreatedAt > knownAsOf)
        {
            Hold("$day", "policy_or_rate_not_applicable");
            return Finish();
        }

        BillingPolicyTerms? terms;
        BillingRateTerms? pricing;

        try
        {
            terms = JsonSerializer.Deserialize<BillingPolicyTerms>(
                policy.RuleJson, JsonOptions);

            pricing = JsonSerializer.Deserialize<BillingRateTerms>(
                rate.RuleJson, JsonOptions);
        }
        catch (JsonException)
        {
            Hold("$day", "invalid_policy_or_rate");
            return Finish();
        }

        if (terms is null || !ValidTerms(terms) ||
            pricing is null ||
            pricing.Currency != "USD" ||
            pricing.AmountPerUnit < 0 ||
            decimal.Round(pricing.AmountPerUnit, 2) !=
                pricing.AmountPerUnit)
        {
            Hold("$day", "invalid_policy_or_rate");
            return Finish();
        }

        var time = new AgencyTimeProvider(agency.IanaTimeZone);
        var zone = time.AgencyZone;

        var midnight = localDay.ToDateTime(TimeOnly.MinValue);
        var nextMidnight = localDay.AddDays(1)
            .ToDateTime(TimeOnly.MinValue);

        if (zone.IsInvalidTime(midnight) ||
            zone.IsAmbiguousTime(midnight) ||
            zone.IsInvalidTime(nextMidnight) ||
            zone.IsAmbiguousTime(nextMidnight))
        {
            Hold("$day", "ambiguous_local_day_boundary");
            return Finish();
        }

        var dayStart = new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(midnight, zone));

        var dayEnd = new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(nextMidnight, zone));

        var events = snapshot.Events
            .Where(e => TouchesDay(
                e, localDay, dayStart, dayEnd, time))
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .ToArray();

        var allIds = snapshot.Events
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);

        var candidates = new List<CaseEvent>();

        foreach (var entry in events)
        {
            if (entry.SystemKnownAt > knownAsOf ||
                (entry.PreviousEventId is not null &&
                 allIds.Contains(entry.PreviousEventId)))
            {
                Hold(entry.Id, "unresolved_event_snapshot");
                trace.Add(new(entry.Id, "held", 0, 0));
                continue;
            }

            if (terms.ExcludedKinds.Contains(
                entry.Kind, StringComparer.Ordinal))
            {
                trace.Add(new(
                    entry.Id, "excluded_activity", 0, 0));
                continue;
            }

            if (!terms.EligibleKinds.Contains(
                    entry.Kind, StringComparer.Ordinal) ||
                !terms.EligibleChannels.Contains(
                    entry.Channel, StringComparer.Ordinal))
            {
                Hold(entry.Id, "activity_eligibility_unspecified");
                trace.Add(new(entry.Id, "held", 0, 0));
                continue;
            }

            if (entry.End is { } end && end > knownAsOf)
            {
                Hold(entry.Id, "interval_not_yet_complete");
                trace.Add(new(entry.Id, "held", 0, 0));
                continue;
            }

            candidates.Add(entry);
        }

        // Reuse the accepted M1 verified-interval rules.
        var intervalDecision = BillingHoldRules.Evaluate(
            snapshot,
            candidates.Select(e => e.Id),
            evidence);

        holds.AddRange(intervalDecision.Holds);

        var invalidIds = intervalDecision.Holds
            .Select(h => h.EventId)
            .ToHashSet(StringComparer.Ordinal);

        var valid = candidates
            .Where(e => !invalidIds.Contains(e.Id))
            .ToDictionary(e => e.Id, StringComparer.Ordinal);

        foreach (var entry in candidates.Where(
            e => invalidIds.Contains(e.Id)))
            trace.Add(new(entry.Id, "held", 0, 0));

        var excluded = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var group in duplicates.GroupBy(
            d => d.DuplicateEventId, StringComparer.Ordinal))
        {
            var resolutions = group.ToArray();

            if (resolutions.Length != 1)
            {
                Hold(group.Key, "duplicate_resolution_conflict");
                continue;
            }

            var d = resolutions[0];

            if (!d.Verified ||
                string.IsNullOrWhiteSpace(d.EvidenceId) ||
                d.DuplicateEventId == d.CanonicalEventId ||
                !valid.TryGetValue(
                    d.DuplicateEventId, out var duplicate) ||
                !valid.TryGetValue(
                    d.CanonicalEventId, out var canonical) ||
                duplicates.Any(other =>
                    other.DuplicateEventId == d.CanonicalEventId) ||
                !SameActivity(duplicate, canonical))
            {
                Hold(group.Key, "duplicate_resolution_invalid");
                continue;
            }

            excluded.Add(duplicate.Id);
        }

        var active = valid.Values
            .Where(e => !excluded.Contains(e.Id))
            .OrderBy(e => e.Start)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToArray();

        foreach (var id in excluded)
            trace.Add(new(id, "verified_duplicate", 0, 0));

        // Unresolved overlapping work cannot be released.
        for (var i = 0; i < active.Length; i++)
        {
            for (var j = i + 1; j < active.Length; j++)
            {
                if (active[j].Start!.Value >= active[i].End!.Value)
                    break;

                Hold(active[i].Id, "unresolved_overlap");
                Hold(active[j].Id, "unresolved_overlap");
            }
        }

        foreach (var entry in active)
        {
            var start = entry.Start!.Value;
            var end = entry.End!.Value;

            if (!terms.SplitAtLocalMidnight &&
                (start < dayStart || end > dayEnd))
            {
                Hold(entry.Id, "cross_day_policy_unspecified");
                trace.Add(new(entry.Id, "held", 0, 0));
                continue;
            }

            var clippedStart = start < dayStart ? dayStart : start;
            var clippedEnd = end > dayEnd ? dayEnd : end;

            var elapsedTicks = (clippedEnd - clippedStart).Ticks;

            var minutes =
                (decimal)elapsedTicks / TimeSpan.TicksPerMinute;

            computed += minutes;

            var matching = shares
                .Where(a => a.EventId == entry.Id)
                .ToArray();

            if (matching.Length != 1)
            {
                Hold(entry.Id, "allocation_missing_or_conflicting");
                trace.Add(new(entry.Id, "held", minutes, 0));
                continue;
            }

            var allocation = matching[0];

            if (!allocation.Verified ||
                string.IsNullOrWhiteSpace(allocation.EvidenceId) ||
                allocation.Numerator <= 0 ||
                allocation.Denominator <= 0 ||
                allocation.Numerator > allocation.Denominator)
            {
                Hold(entry.Id, "allocation_invalid");
                trace.Add(new(entry.Id, "held", minutes, 0));
                continue;
            }

            var allocatedTicks =
                (decimal)elapsedTicks * allocation.Numerator;

            var divisor =
                (decimal)TimeSpan.TicksPerMinute *
                allocation.Denominator;

            // No invented fractional-minute rounding policy.
            if (allocatedTicks % divisor != 0)
            {
                Hold(entry.Id, "fractional_minute_policy_required");
                trace.Add(new(entry.Id, "held", minutes, 0));
                continue;
            }

            var contribution = allocatedTicks / divisor;
            counted += contribution;

            trace.Add(new(
                entry.Id, "counted", minutes, contribution));
        }

        if (holds.Count != 0)
            return Finish();

        if (counted == 0)
            return Finish(0, 0m);

        var band = terms.UnitBands.SingleOrDefault(
            b => counted >= b.MinimumMinutes &&
                 counted <= b.MaximumMinutes);

        if (band is null)
        {
            Hold("$day", "unit_band_unspecified");
            return Finish();
        }

        try
        {
            return Finish(
                band.Units,
                checked(band.Units * pricing.AmountPerUnit));
        }
        catch (OverflowException)
        {
            Hold("$day", "amount_overflow");
            return Finish();
        }
    }

    internal static bool ValidTerms(BillingPolicyTerms terms)
    {
        if (terms.EligibleKinds is null ||
            terms.ExcludedKinds is null ||
            terms.EligibleChannels is null ||
            terms.UnitBands is null ||
            terms.EligibleKinds.Length == 0 ||
            terms.EligibleChannels.Length == 0 ||
            terms.UnitBands.Length == 0 ||
            terms.UnitBands.Any(b => b is null) ||
            terms.EligibleKinds.Any(string.IsNullOrWhiteSpace) ||
            terms.ExcludedKinds.Any(string.IsNullOrWhiteSpace) ||
            terms.EligibleChannels.Any(string.IsNullOrWhiteSpace) ||
            terms.EligibleKinds.Intersect(
                terms.ExcludedKinds,
                StringComparer.Ordinal).Any())
            return false;

        var bands = terms.UnitBands
            .OrderBy(b => b.MinimumMinutes)
            .ToArray();

        for (var i = 0; i < bands.Length; i++)
        {
            var b = bands[i];

            if (b.MinimumMinutes < 0 ||
                b.MaximumMinutes < b.MinimumMinutes ||
                b.Units < 0)
                return false;

            if (i > 0 &&
                bands[i - 1].MaximumMinutes >= b.MinimumMinutes)
                return false;
        }

        return true;
    }

    private static bool TouchesDay(
        CaseEvent entry,
        DateOnly localDay,
        DateTimeOffset dayStart,
        DateTimeOffset dayEnd,
        AgencyTimeProvider time)
    {
        if (entry.Start is { } start &&
            entry.End is { } end &&
            end > start)
            return start < dayEnd && end > dayStart;

        return time.LocalDay(
            entry.Start ??
            entry.End ??
            entry.BusinessEffectiveAt) == localDay;
    }

    private static bool SameActivity(
        CaseEvent first,
        CaseEvent second) =>
        first.Kind == second.Kind &&
        first.Channel == second.Channel &&
        first.AuthorId == second.AuthorId &&
        first.ParticipantId == second.ParticipantId &&
        first.Start == second.Start &&
        first.End == second.End &&
        first.ConfirmedFacts
            .OrderBy(f => f.Id, StringComparer.Ordinal)
            .SequenceEqual(second.ConfirmedFacts
                .OrderBy(f => f.Id, StringComparer.Ordinal));
}
