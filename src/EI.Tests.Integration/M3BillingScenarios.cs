using System.Globalization;
using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M3BillingScenarios
{
    private sealed record Inputs(
        Agency Agency,
        CaseSnapshot Snapshot,
        DateOnly Day,
        DateTimeOffset KnownAsOf,
        PolicyRule Policy,
        PolicyRule Rate,
        VerifiedIntervalEvidence[] Verification,
        BillingAllocation[] Allocations,
        BillingDuplicateResolution[] Duplicates)
    {
        public BillingDayCalculation Calculate() =>
            BillingCalculationRules.Calculate(
                Agency, Snapshot, Day, KnownAsOf,
                Policy, Rate, Verification,
                Allocations, Duplicates);

        public Inputs WithEvents(params CaseEvent[] events) =>
            this with
            {
                Snapshot = new CaseSnapshot(
                    Snapshot.Case, events)
            };

        public Inputs VerifiedEvents(params CaseEvent[] events) =>
            WithEvents(events) with
            {
                Verification = events.Select(e =>
                    Evidence(this, e)).ToArray(),
                Allocations = events.Select(e =>
                    Share(this, e)).ToArray()
            };
    }

    private static JsonDocument Load() =>
        JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory,
                "acceptance", "EI_Synthetic_Cases.json")));

    private static string Text(JsonElement e, string name) =>
        e.GetProperty(name).GetString()!;

    private static string? OptionalText(
        JsonElement e, string name) =>
        e.TryGetProperty(name, out var value)
            ? value.GetString()
            : null;

    private static DateOnly ReadDay(string value) =>
        DateOnly.ParseExact(
            value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Instant(string value) =>
        DateTimeOffset.Parse(
            value, CultureInfo.InvariantCulture);

    private static PolicyRule ReadPolicy(
        JsonElement element,
        string activity,
        RecordStamp stamp) =>
        new(
            Text(element, "id"),
            "NYC",
            activity,
            "SYNTHETIC-NOT-AUTHORITATIVE",
            "M3 acceptance fixture",
            ReadDay(Text(element, "effective_from")),
            null,
            element.GetProperty("terms").GetRawText(),
            element.GetProperty("version").GetInt32(),
            stamp);

    private static Inputs ReadInputs()
    {
        using var document = Load();

        var root = document.RootElement;
        var a = root.GetProperty("agency");

        var c = root.GetProperty("cases")
            .EnumerateArray()
            .Single(e => Text(e, "id") == "DEMO-001");

        var scenario = root.GetProperty("m3_scenarios")
            .GetProperty("T04");

        var stamp = new RecordStamp(
            Text(a, "id"),
            Instant("2026-01-01T00:00:00Z"),
            "SYNTHETIC-SEED");

        var agency = new Agency(
            Text(a, "id"),
            Text(a, "name"),
            Text(a, "iana_tz"),
            stamp);

        var record = new CaseRecord(
            Text(c, "id"),
            Text(c.GetProperty("child"), "id"),
            null,
            ReadDay(Text(c, "referral_date")),
            "OSC-001",
            "active",
            stamp);

        var events = c.GetProperty("events")
            .EnumerateArray()
            .Select(e =>
            {
                var start = Instant(Text(e, "start"));

                var facts = e.TryGetProperty("facts", out var f)
                    ? f.EnumerateArray()
                        .Select(x => new ConfirmedFact(
                            Text(x, "id"),
                            Text(x, "text"),
                            Text(x, "by")))
                        .ToArray()
                    : Array.Empty<ConfirmedFact>();

                return new CaseEvent(
                    Text(e, "id"),
                    record.Id,
                    Text(e, "kind"),
                    "OSC-001",
                    OptionalText(e, "participant"),
                    OptionalText(e, "channel") ?? "recorded",
                    start,
                    Instant(Text(e, "end")),
                    facts,
                    null,
                    start,
                    start,
                    null,
                    stamp);
            }).ToArray();

        var evidence = scenario.GetProperty("verification")
            .EnumerateArray()
            .Select(e => new VerifiedIntervalEvidence(
                agency.Id, record.Id,
                Text(e, "event_id"),
                Instant(Text(e, "start")),
                Instant(Text(e, "end")),
                Text(e, "evidence_id"),
                e.GetProperty("verified").GetBoolean()))
            .ToArray();

        var allocations = scenario.GetProperty("allocations")
            .EnumerateArray()
            .Select(e => new BillingAllocation(
                agency.Id, record.Id,
                Text(e, "event_id"),
                e.GetProperty("numerator").GetInt32(),
                e.GetProperty("denominator").GetInt32(),
                Text(e, "evidence_id"),
                e.GetProperty("verified").GetBoolean()))
            .ToArray();

        return new Inputs(
            agency,
            new CaseSnapshot(record, events),
            ReadDay(Text(scenario, "local_day")),
            Instant(Text(scenario, "known_as_of")),
            ReadPolicy(scenario.GetProperty("policy"),
                "service_coordination_billing", stamp),
            ReadPolicy(scenario.GetProperty("rate"),
                "service_coordination_rate", stamp),
            evidence,
            allocations,
            Array.Empty<BillingDuplicateResolution>());
    }

    private static CaseEvent Copy(
        CaseEvent original,
        string id,
        DateTimeOffset? start,
        DateTimeOffset? end,
        string? kind = null,
        string? channel = null,
        string? previousId = null) =>
        new(
            id, original.CaseId,
            kind ?? original.Kind,
            original.AuthorId,
            original.ParticipantId,
            channel ?? original.Channel,
            start, end,
            original.ConfirmedFacts,
            original.SourceBlobId,
            original.BusinessEffectiveAt,
            original.SystemKnownAt,
            previousId,
            original.Stamp);

    private static VerifiedIntervalEvidence Evidence(
        Inputs i, CaseEvent e) =>
        new(
            i.Agency.Id, e.CaseId, e.Id,
            e.Start!.Value, e.End!.Value,
            "SYNTHETIC-EVIDENCE-" + e.Id, true);

    private static BillingAllocation Share(
        Inputs i, CaseEvent e,
        int numerator = 1, int denominator = 1) =>
        new(
            i.Agency.Id, e.CaseId, e.Id,
            numerator, denominator,
            "SYNTHETIC-SHARE-" + e.Id, true);

    private static Inputs Interval(int minutes, int seconds = 0)
    {
        var i = ReadInputs();
        var original = i.Snapshot.Events.First();
        var start = original.Start!.Value;

        return i.VerifiedEvents(Copy(
            original, original.Id, start,
            start.AddMinutes(minutes).AddSeconds(seconds)));
    }

    private static void Held(
        BillingDayCalculation result,
        string reason)
    {
        Assert.True(result.OnHold);
        Assert.Null(result.Units);
        Assert.Null(result.Amount);
        Assert.Contains(result.Holds, h => h.Reason == reason);
    }

    internal static BillingDayCalculation GoldenCalculation() =>
        ReadInputs().Calculate();

    internal static BillingDayCalculation CorrectedCalculation(
        SignedBillingCorrection correction,
        string correctedKind)
    {
        var i = ReadInputs();

        var original = i.Snapshot.Events.Single(
            e => e.Id == correction.PreviousEventId);

        var replacement = new CaseEvent(
            correction.CorrectedEventId,
            original.CaseId,
            correctedKind,
            original.AuthorId,
            original.ParticipantId,
            original.Channel,
            original.Start,
            original.End,
            original.ConfirmedFacts,
            correction.EvidenceId,
            original.BusinessEffectiveAt,
            correction.KnownAt,
            original.Id,
            new RecordStamp(
                i.Agency.Id,
                correction.KnownAt,
                "SYNTHETIC-CORRECTION"));

        var events = i.Snapshot.Events
            .Select(e => e.Id == original.Id
                ? replacement
                : e)
            .ToArray();

        return (i.WithEvents(events) with
        {
            KnownAsOf = correction.KnownAt,
            Verification = i.Verification.Where(
                e => e.EventId != original.Id).ToArray(),
            Allocations = i.Allocations.Where(
                e => e.EventId != original.Id).ToArray()
        }).Calculate();
    }

    internal static void T04()
    {
        using var document = Load();

        var expected = document.RootElement
            .GetProperty("expected_results")
            .GetProperty("T04");

        var i = ReadInputs();
        var result = i.Calculate();

        Assert.False(result.OnHold);
        Assert.Empty(result.Holds);

        Assert.Equal(
            expected.GetProperty("events_counted").GetInt32(),
            result.Trace.Count);

        Assert.Equal(16m, result.ComputedMinutes);

        Assert.Equal(
            (decimal)expected.GetProperty("eligible_minutes")
                .GetInt32(),
            result.CountedMinutes);

        Assert.Equal<int?>(
            expected.GetProperty("sc_units").GetInt32(),
            result.Units);

        Assert.Equal<decimal?>(
            decimal.Parse(Text(expected, "amount_usd"),
                CultureInfo.InvariantCulture),
            result.Amount);

        Assert.Equal(
            new[] { "E01", "E02" },
            result.Trace.Where(t => t.Disposition == "counted")
                .Select(t => t.EventId).ToArray());

        Assert.Equal(
            new[] { "E03", "E04", "E05" },
            result.Trace
                .Where(t => t.Disposition == "excluded_activity")
                .Select(t => t.EventId).ToArray());

        Assert.Equal("service_coordination", result.Activity);

        Assert.Equal(
            expected.GetProperty("speech_visits").GetInt32(),
            i.Snapshot.Events.Count(e =>
                e.Kind == "speech_visit" &&
                result.Trace.Any(t =>
                    t.EventId == e.Id &&
                    t.Disposition == "counted")));

        Assert.Same(i.Policy, result.PolicySnapshot);
        Assert.Same(i.Rate, result.RateSnapshot);
        Assert.Same(i.Snapshot, result.SourceSnapshot);
        Assert.Equal(2, result.Verification.Count);
        Assert.Equal(2, result.Allocations.Count);
    }

    [Theory]
    [InlineData(6, 1)]
    [InlineData(15, 1)]
    [InlineData(16, 2)]
    [InlineData(30, 2)]
    [InlineData(31, 3)]
    [InlineData(45, 3)]
    public void Unit_boundaries(int minutes, int units)
    {
        var result = Interval(minutes).Calculate();

        Assert.False(result.OnHold);
        Assert.Equal((decimal)minutes, result.CountedMinutes);
        Assert.Equal<int?>(units, result.Units);
        Assert.Equal<decimal?>(units * 19.09m, result.Amount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(46)]
    [InlineData(60)]
    public void Unspecified_bands_hold(int minutes) =>
        Held(Interval(minutes).Calculate(),
            "unit_band_unspecified");

    [Fact]
    public void Empty_day_has_no_financial_effect()
    {
        var result = ReadInputs().VerifiedEvents().Calculate();

        Assert.False(result.OnHold);
        Assert.Empty(result.Trace);
        Assert.Equal(0m, result.CountedMinutes);
        Assert.Equal<int?>(0, result.Units);
        Assert.Equal<decimal?>(0m, result.Amount);
    }

    [Fact]
    public void Missing_end_preserves_M1_hold()
    {
        var i = ReadInputs();
        var target = i.Snapshot.Events.Single(e => e.Id == "E02");

        var incomplete = Copy(
            target, target.Id, target.Start, null);

        Held(i.WithEvents(i.Snapshot.Events.Select(e =>
                e.Id == target.Id ? incomplete : e).ToArray())
                .Calculate(),
            "missing_or_invalid_interval");

        Assert.Null(incomplete.End);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_or_mismatched_verification(bool mismatch)
    {
        var i = ReadInputs();

        var evidence = mismatch
            ? i.Verification.Select(e =>
                e.EventId == "E02"
                    ? e with { End = e.End.AddMinutes(1) }
                    : e).ToArray()
            : i.Verification.Where(
                e => e.EventId != "E02").ToArray();

        Held((i with { Verification = evidence }).Calculate(),
            "interval_not_verified");
    }

    [Fact]
    public void Exact_shared_sibling_allocation()
    {
        var i = Interval(18);
        var e = Assert.Single(i.Snapshot.Events);

        var result = (i with
        {
            Allocations = new[] { Share(i, e, 1, 2) }
        }).Calculate();

        Assert.False(result.OnHold);
        Assert.Equal(18m, result.ComputedMinutes);
        Assert.Equal(9m, result.CountedMinutes);
        Assert.Equal<int?>(1, result.Units);
        Assert.Equal<decimal?>(19.09m, result.Amount);
    }

    [Fact]
    public void Fractional_allocation_holds()
    {
        var i = Interval(15);
        var e = Assert.Single(i.Snapshot.Events);

        Held((i with
        {
            Allocations = new[] { Share(i, e, 1, 2) }
        }).Calculate(), "fractional_minute_policy_required");
    }

    [Fact]
    public void Subminute_interval_is_not_rounded() =>
        Held(Interval(15, 30).Calculate(),
            "fractional_minute_policy_required");

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(-1, 2)]
    public void Invalid_allocation_holds(int n, int d)
    {
        var i = Interval(18);
        var e = Assert.Single(i.Snapshot.Events);

        Held((i with
        {
            Allocations = new[] { Share(i, e, n, d) }
        }).Calculate(), "allocation_invalid");
    }

    [Fact]
    public void Missing_allocation_holds()
    {
        var i = Interval(18);

        Held((i with
        {
            Allocations = Array.Empty<BillingAllocation>()
        }).Calculate(), "allocation_missing_or_conflicting");
    }

    [Fact]
    public void Conflicting_allocations_hold()
    {
        var i = Interval(18);

        Held((i with
        {
            Allocations = i.Allocations
                .Concat(i.Allocations).ToArray()
        }).Calculate(), "allocation_missing_or_conflicting");
    }

    [Fact]
    public void Unverified_allocation_holds()
    {
        var i = Interval(18);

        Held((i with
        {
            Allocations = i.Allocations
                .Select(a => a with { Verified = false })
                .ToArray()
        }).Calculate(), "allocation_invalid");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Duplicate_requires_explicit_resolution(bool resolved)
    {
        var i = Interval(9);
        var first = Assert.Single(i.Snapshot.Events);
        var second = Copy(first, "DUPLICATE",
            first.Start, first.End);

        var candidate = i.VerifiedEvents(first, second);

        if (!resolved)
        {
            Held(candidate.Calculate(), "unresolved_overlap");
            return;
        }

        var result = (candidate with
        {
            Duplicates = new[]
            {
                new BillingDuplicateResolution(
                    i.Agency.Id, first.CaseId,
                    second.Id, first.Id,
                    "SYNTHETIC-DUPLICATE-REVIEW", true)
            }
        }).Calculate();

        Assert.False(result.OnHold);
        Assert.Equal(9m, result.CountedMinutes);
        Assert.Equal<decimal?>(19.09m, result.Amount);

        Assert.Contains(result.Trace,
            t => t.EventId == second.Id &&
                 t.Disposition == "verified_duplicate");
    }

    [Fact]
    public void Different_intervals_cannot_be_declared_duplicates()
    {
        var i = Interval(9);
        var first = Assert.Single(i.Snapshot.Events);

        var second = Copy(first, "SECOND",
            first.Start!.Value.AddMinutes(2),
            first.End!.Value.AddMinutes(2));

        Held((i.VerifiedEvents(first, second) with
        {
            Duplicates = new[]
            {
                new BillingDuplicateResolution(
                    i.Agency.Id, first.CaseId,
                    second.Id, first.Id,
                    "SYNTHETIC-DUPLICATE-REVIEW", true)
            }
        }).Calculate(), "duplicate_resolution_invalid");
    }

    [Fact]
    public void Adjacent_intervals_do_not_overlap()
    {
        var i = Interval(9);
        var first = Assert.Single(i.Snapshot.Events);

        var second = Copy(first, "ADJACENT",
            first.End, first.End!.Value.AddMinutes(7));

        var result = i.VerifiedEvents(first, second).Calculate();

        Assert.False(result.OnHold);
        Assert.Equal(16m, result.CountedMinutes);
        Assert.Equal<decimal?>(38.18m, result.Amount);
    }

    [Fact]
    public void Local_midnight_splits_elapsed_minutes()
    {
        var i = ReadInputs();
        var original = i.Snapshot.Events.First();

        var crossing = Copy(original, original.Id,
            Instant("2026-10-27T03:50:00Z"),
            Instant("2026-10-27T04:10:00Z"));

        var candidate = i.VerifiedEvents(crossing);

        var first = candidate.Calculate();
        var second = (candidate with
        {
            Day = candidate.Day.AddDays(1)
        }).Calculate();

        Assert.False(first.OnHold);
        Assert.False(second.OnHold);
        Assert.Equal(10m, first.CountedMinutes);
        Assert.Equal(10m, second.CountedMinutes);
        Assert.Equal(20m,
            first.CountedMinutes + second.CountedMinutes);
    }

    [Fact]
    public void Daylight_saving_fallback_uses_elapsed_time()
    {
        var i = ReadInputs();
        var original = i.Snapshot.Events.First();

        var entry = Copy(original, original.Id,
            Instant("2026-11-01T01:50:00-04:00"),
            Instant("2026-11-01T01:10:00-05:00"));

        var result = (i.VerifiedEvents(entry) with
        {
            Day = ReadDay("2026-11-01"),
            KnownAsOf = Instant("2026-11-02T12:00:00Z")
        }).Calculate();

        Assert.False(result.OnHold);
        Assert.Equal(20m, result.CountedMinutes);
        Assert.Equal<int?>(2, result.Units);
    }

    [Fact]
    public void Policy_must_be_effective()
    {
        var i = ReadInputs();

        Held((i with { Day = ReadDay("2025-12-31") })
            .Calculate(), "policy_or_rate_not_applicable");
    }

    [Fact]
    public void Unknown_activity_holds()
    {
        var i = Interval(9);
        var e = Assert.Single(i.Snapshot.Events);

        Held(i.WithEvents(Copy(e, e.Id,
            e.Start, e.End, "unknown_activity"))
            .Calculate(), "activity_eligibility_unspecified");
    }

    [Fact]
    public void Unknown_channel_holds()
    {
        var i = Interval(9);
        var e = Assert.Single(i.Snapshot.Events);

        Held(i.WithEvents(Copy(e, e.Id,
            e.Start, e.End, channel: "unknown_channel"))
            .Calculate(), "activity_eligibility_unspecified");
    }

    [Fact]
    public void Cross_case_allocation_is_rejected()
    {
        var i = Interval(9);

        Assert.Throws<ArgumentException>(() =>
            (i with
            {
                Allocations = i.Allocations.Select(a =>
                    a with { CaseId = "OTHER-CASE" }).ToArray()
            }).Calculate());
    }

    [Fact]
    public void Cross_agency_evidence_is_rejected()
    {
        var i = Interval(9);

        Assert.Throws<ArgumentException>(() =>
            (i with
            {
                Verification = i.Verification.Select(e =>
                    e with { AgencyId = "OTHER-AGENCY" })
                    .ToArray()
            }).Calculate());
    }

    [Fact]
    public void Original_and_correction_in_same_snapshot_hold()
    {
        var i = Interval(9);
        var e = Assert.Single(i.Snapshot.Events);

        var correction = Copy(e, "CORRECTION",
            e.Start, e.End, previousId: e.Id);

        Held(i.VerifiedEvents(e, correction).Calculate(),
            "unresolved_event_snapshot");
    }

    [Fact]
    public void Input_order_does_not_change_result()
    {
        var i = ReadInputs();
        var first = i.Calculate();

        var second = (i.WithEvents(
            i.Snapshot.Events.Reverse().ToArray()) with
        {
            Verification = Enumerable.Reverse(i.Verification).ToArray(),
            Allocations = Enumerable.Reverse(i.Allocations).ToArray()
        }).Calculate();

        Assert.Equal(first.CountedMinutes, second.CountedMinutes);
        Assert.Equal(first.Units, second.Units);
        Assert.Equal(first.Amount, second.Amount);
        Assert.Equal(first.Trace.ToArray(), second.Trace.ToArray());
    }

    [Fact]
    public void Future_interval_cannot_be_billed()
    {
        var i = Interval(9);
        var e = Assert.Single(i.Snapshot.Events);

        Held((i with
        {
            KnownAsOf = e.Start!.Value.AddMinutes(1)
        }).Calculate(), "interval_not_yet_complete");
    }
}
