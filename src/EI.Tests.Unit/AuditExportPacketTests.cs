using EI.Data;
using Xunit;

namespace EI.Tests.Unit;

public sealed class AuditExportPacketTests
{
    [Fact]
    public void Packet_is_reproducible_for_same_ordered_input()
    {
        var at = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var entries = new[]
        {
            new AuditExportEntry(2, "b", "actor", "audit", "read", "case", "CASE-1", at, "a".PadLeft(64, 'a'), null, "b".PadLeft(64, 'b')),
            new AuditExportEntry(1, "a", "actor", "audit", "open", "case", "CASE-1", at, "c".PadLeft(64, 'c'), null, "d".PadLeft(64, 'd'))
        };

        var first = AuditExportPacketBuilder.Build("AGY-A", "CASE-1", entries, at);
        var second = AuditExportPacketBuilder.Build("AGY-A", "CASE-1", entries.Reverse().ToArray(), at);

        Assert.Equal(first.Manifest, second.Manifest);
        Assert.Equal(first.Jsonl, second.Jsonl);
        Assert.Equal(first.Manifest.JsonlSha256, EI.Shared.ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(first.Jsonl)));
    }

    [Fact]
    public void Legal_hold_does_not_change_the_retention_deadline()
    {
        var at = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var packet = AuditExportPacketBuilder.Build("AGY-A", "CASE-1", Array.Empty<AuditExportEntry>(), at, legalHold: true);

        Assert.True(packet.Manifest.LegalHold);
        Assert.Equal(at.AddYears(6), packet.Manifest.RetainUntil);
    }

    [Fact]
    public void Retention_planner_suppresses_legal_hold_disposition()
    {
        var at = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var held = AuditRetentionPlanner.Plan("CASE-1", at.AddYears(-1), true, at);
        var expired = AuditRetentionPlanner.Plan("CASE-2", at.AddYears(-1), false, at);

        Assert.Equal("legal_hold", held.Disposition);
        Assert.Equal("eligible_for_review", expired.Disposition);
    }

    [Fact]
    public void Tampering_with_jsonl_is_a_release_block()
    {
        var at = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var packet = AuditExportPacketBuilder.Build("AGY-A", "CASE-1", Array.Empty<AuditExportEntry>(), at);
        var tampered = packet with { Jsonl = "tampered\n" };

        Assert.Throws<InvalidDataException>(() => AuditExportVerifier.Verify(tampered));
    }
}
