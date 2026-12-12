using System.Reflection;
using System.Text;
using EI.Domain;
using EI.Rules;
using EI.Shared;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M1FoundationTests
{
    private static readonly DateTimeOffset StampTime =
        new(2026, 11, 1, 4, 30, 0, TimeSpan.Zero);

    private static readonly RecordStamp Stamp =
        new("AGY-A", StampTime, "OSC-001");

    private static CaseRecord Referral(DateOnly date) =>
        new("DEMO-001", "CHD-001", null, date,
            null, "referred", Stamp);

    private static CaseEvent Event(
        string id = "E01",
        string caseId = "DEMO-001",
        RecordStamp? stamp = null,
        IEnumerable<ConfirmedFact>? facts = null,
        string? previousId = null) =>
        new(
            id,
            caseId,
            "contact",
            "OSC-001",
            null,
            "live_phone",
            StampTime,
            null,
            facts ?? Array.Empty<ConfirmedFact>(),
            null,
            StampTime,
            StampTime.AddMinutes(1),
            previousId,
            stamp ?? Stamp);

    [Theory]
    [InlineData(2026, 9, 1, 2026, 10, 15)]
    [InlineData(2026, 11, 1, 2026, 12, 15)]
    [InlineData(2026, 12, 20, 2027, 2, 2)]
    [InlineData(2028, 2, 1, 2028, 3, 16)]
    public void Referral_day_is_day_one(
        int y, int m, int d, int ey, int em, int ed)
    {
        var snapshot = new CaseSnapshot(
            Referral(new DateOnly(y, m, d)),
            Array.Empty<CaseEvent>());

        Assert.Equal(
            new DateOnly(ey, em, ed),
            ReferralDeadlines.Day45(snapshot));
    }

    [Fact]
    public void Referral_clock_requires_a_snapshot()
    {
        var error = Assert.Throws<ArgumentNullException>(() =>
        {
            ReferralDeadlines.Day45(null!);
        });

        Assert.Equal("snapshot", error.ParamName);
    }

    [Fact]
    public void Dst_boundary_uses_agency_calendar_days()
    {
        var clock = new AgencyTimeProvider(
            "America/New_York",
            new FrozenClock(StampTime));

        Assert.Equal(
            new DateOnly(2026, 10, 31),
            clock.LocalDay(StampTime.AddHours(-1)));

        Assert.Equal(
            new DateOnly(2026, 11, 1),
            clock.LocalToday());

        // Both repeated local 01:30 occurrences share the same date.
        Assert.Equal(
            clock.LocalToday(),
            clock.LocalDay(StampTime.AddHours(1)));

        Assert.Equal(
            clock.LocalToday(),
            clock.LocalDay(StampTime.AddHours(2)));

        Assert.Equal(TimeSpan.Zero, clock.UtcNow().Offset);

        Assert.Equal(
            new DateOnly(2026, 12, 15),
            ReferralDeadlines.Day45(
                new CaseSnapshot(
                    Referral(clock.LocalToday()),
                    Array.Empty<CaseEvent>())));
    }

    [Fact]
    public void Unrecognized_zone_is_rejected() =>
        Assert.Throws<ArgumentException>(
            () => new AgencyTimeProvider("Not/A/Zone"));

    [Fact]
    public void Hash_is_canonical_and_sensitive_to_exact_bytes()
    {
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            ContentHash.Sha256(Encoding.UTF8.GetBytes("abc")));

        Assert.NotEqual(
            ContentHash.Sha256(Encoding.UTF8.GetBytes("abc")),
            ContentHash.Sha256(Encoding.UTF8.GetBytes("ABC")));
    }

    [Fact]
    public void Snapshot_rejects_cross_case_cross_agency_and_duplicates()
    {
        var c = Referral(new DateOnly(2026, 11, 1));

        Assert.Throws<ArgumentException>(
            () => new CaseSnapshot(
                c, new[] { Event(caseId: "OTHER") }));

        Assert.Throws<ArgumentException>(
            () => new CaseSnapshot(
                c,
                new[]
                {
                    Event(stamp: new RecordStamp(
                        "AGY-B", StampTime, "OSC-001"))
                }));

        var first = new CaseSnapshot(c, new[] { Event() });

        Assert.Throws<ArgumentException>(
            () => first.WithEvent(Event()));
    }

    [Fact]
    public void Snapshot_preserves_prior_events_and_missing_end()
    {
        var facts = new List<ConfirmedFact>
        {
            new("F1", "Synthetic fact", "parent")
        };

        var original = Event(facts: facts);
        facts.Clear();

        var before = new CaseSnapshot(
            Referral(new DateOnly(2026, 11, 1)),
            new[] { original });

        var after = before.WithEvent(
            Event("E02", previousId: "E01"));

        Assert.Single(before.Events);
        Assert.Equal(2, after.Events.Count);
        Assert.Same(original, after.Events[0]);
        Assert.Single(original.ConfirmedFacts);
        Assert.Null(original.End);

        Assert.Equal(
            "E01", after.Events[1].PreviousEventId);

        Assert.NotEqual(
            original.BusinessEffectiveAt,
            original.SystemKnownAt);

        Assert.Throws<ArgumentException>(
            () => Event(previousId: "E01"));
    }

    [Fact]
    public void Record_metadata_validates_ids_and_normalizes_utc()
    {
        Assert.Throws<ArgumentException>(
            () => new RecordStamp(" ", StampTime, "OSC-001"));

        Assert.Throws<ArgumentException>(
            () => new Agency(
                "AGY-B", "Agency", "America/New_York", Stamp));

        var local = StampTime.ToOffset(TimeSpan.FromHours(-4));

        var stamp = new RecordStamp(
            "AGY-A", local, "OSC-001");

        Assert.Equal(TimeSpan.Zero, stamp.CreatedAt.Offset);
        Assert.Equal(StampTime, stamp.CreatedAt);
    }

    [Fact]
    public void Domain_and_rules_cannot_reference_agents()
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);

        var pending = new Stack<Assembly>(
            new[]
            {
                typeof(CaseRecord).Assembly,
                typeof(ReferralDeadlines).Assembly
            });

        while (pending.TryPop(out var assembly))
        {
            if (!visited.Add(assembly.GetName().Name!))
                continue;

            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                Assert.NotEqual("EI.Agents", reference.Name);

                if (reference.Name?.StartsWith(
                    "EI.", StringComparison.Ordinal) == true)
                    pending.Push(Assembly.Load(reference));
            }
        }
    }

    private sealed class FrozenClock(DateTimeOffset instant)
        : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
    }
}
