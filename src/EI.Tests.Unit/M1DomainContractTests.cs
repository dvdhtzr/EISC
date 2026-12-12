using EI.Domain;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M1DomainContractTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 26, 9, 0, 0, TimeSpan.FromHours(-4));

    private static readonly RecordStamp Stamp =
        new("AGY-A", Now, "USER-001");

    private static BillingLineRecord Line(
        string id = "LINE-001",
        int computed = 16,
        int counted = 16,
        int units = 2) =>
        new(
            id,
            "DEMO-001",
            "SERVICE-001",
            "AUTH-001",
            new DateOnly(2026, 10, 26),
            computed,
            counted,
            units,
            "SYNTHETIC-RATE-V1",
            38.18m,
            null,
            null,
            null,
            null,
            Stamp);

    [Fact]
    public void Billing_domain_preserves_facts_and_rejects_invalid_counts()
    {
        var line = Line();

        Assert.Equal(16, line.ComputedMinutes);
        Assert.Equal(16, line.CountedMinutes);
        Assert.Equal(2, line.Units);
        Assert.Equal(38.18m, line.Amount);

        Assert.Throws<ArgumentException>(
            () => Line(id: ""));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Line(computed: -1));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Line(counted: -1));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Line(units: -1));
    }

    [Fact]
    public void Audit_domain_requires_canonical_hashes_and_utc()
    {
        var hash = new string('a', 64);
        var previous = new string('b', 64);

        AuditEventRecord Audit(
            string requestHash,
            string? previousHash) =>
            new(
                "AUDIT-001",
                "USER-001",
                "service_coordination",
                "record",
                "event",
                "E01",
                Now,
                requestHash,
                previousHash,
                Stamp);

        var first = Audit(hash, null);
        var next = Audit(hash, previous);

        Assert.Equal(TimeSpan.Zero, first.At.Offset);
        Assert.Equal(Now, first.At);
        Assert.Equal(hash, first.RequestHash);
        Assert.Null(first.PreviousHash);
        Assert.Equal(previous, next.PreviousHash);

        Assert.Throws<ArgumentException>(
            () => Audit("not-a-hash", null));

        Assert.Throws<ArgumentException>(
            () => Audit(new string('G', 64), null));

        Assert.Throws<ArgumentException>(
            () => Audit(hash, new string('A', 64)));
    }
}
