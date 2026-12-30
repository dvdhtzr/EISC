using System.Text;
using System.Text.Json;
using EI.Data;
using EI.Shared;
using Xunit;

namespace EI.Tests.Unit;

public sealed class AuditExportPacketTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly AuditExportRelease Release =
        new("payer_audit", "Synthetic payer audit team", "REVIEWER-1");

    private static CaseExportRecord Record(string section, string id, object value) =>
        new(section, id, JsonSerializer.SerializeToElement(value));

    private static readonly CaseExportRecord[] Records =
    [
        Record("audit_entry", "000000000001", new { action = "read" }),
        Record("task", "TASK-2", new { id = "TASK-2", status = "open" }),
        Record("task", "TASK-1", new { id = "TASK-1", status = "closed" }),
        Record("contact", "E01", new { id = "E01", kind = "service_coordination" }),
        Record("document", "BLOB-1", new { id = "BLOB-1", hash = new string('a', 64) }),
        Record("billing_revision", "L01", new { line_id = "L01", revision = 1, state = "Calculated" }),
        Record("billing_revision", "L01", new { line_id = "L01", revision = 2, state = "Submitted" }),
        Record("billing_revision", "L02", new { line_id = "L02", revision = 1, state = "Submitted" }),
        Record("billing_revision", "L02", new { line_id = "L02", revision = 2, state = "Closed" })
    ];

    private static AuditExportPacket Build(
        IReadOnlyCollection<CaseExportRecord>? records = null,
        AuditExportRelease? release = null, bool legalHold = false) =>
        AuditExportPacketBuilder.Build("EXPORT-1", "AGY-A", "CASE-1",
            release ?? Release, records ?? Records, At, legalHold);

    [Fact]
    public void Packet_is_reproducible_whatever_the_input_order()
    {
        var first = Build();
        var second = Build(Records.Reverse().ToArray());

        Assert.Equal(first.Data, second.Data);
        Assert.Equal(first.ManifestBytes, second.ManifestBytes);
    }

    [Fact]
    public void Every_record_is_one_line_that_names_its_section()
    {
        var lines = Encoding.UTF8.GetString(Build().Data)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => JsonSerializer.Deserialize<JsonElement>(x)).ToArray();

        Assert.Equal(Records.Length, lines.Length);
        Assert.Equal("contact", lines[0].GetProperty("section").GetString());
        Assert.Equal("audit_entry", lines[^1].GetProperty("section").GetString());
        Assert.Equal("service_coordination",
            lines[0].GetProperty("record").GetProperty("kind").GetString());
    }

    [Fact]
    public void Manifest_describes_the_release_and_its_file()
    {
        var packet = Build();
        var file = Assert.Single(packet.Manifest.Files);

        Assert.Equal(("payer_audit", "Synthetic payer audit team", "REVIEWER-1"),
            (packet.Manifest.Purpose, packet.Manifest.Recipient, packet.Manifest.PreparedBy));
        Assert.Equal(ContentHash.Sha256(packet.Data), file.Sha256);
        Assert.Equal(packet.Data.Length, file.Bytes);
        Assert.Equal(Records.Length, packet.Manifest.RecordCount);
        Assert.Equal(CaseExportSections.Included.Keys,
            packet.Manifest.Sections.Select(x => x.Name));
        Assert.Equal(2, packet.Manifest.Sections.Single(x => x.Name == "task").Records);
        Assert.Equal(0, packet.Manifest.Sections.Single(x => x.Name == "staffing_action").Records);
    }

    [Fact]
    public void Manifest_lists_what_is_missing_or_unfinished()
    {
        var gaps = Build().Manifest.Gaps.ToDictionary(x => x.Code, x => x.Items);

        Assert.Equal(["BLOB-1"], gaps["original_documents_not_enclosed"]);
        Assert.Equal(["TASK-2"], gaps["open_tasks"]);
        Assert.Equal(["L01"], gaps["unsettled_billing_lines"]);
        Assert.Contains("consent", gaps["sections_without_records"]);
        Assert.DoesNotContain("task", gaps["sections_without_records"]);
        Assert.Contains("indexed_pdf_not_enclosed", gaps.Keys);
        Assert.Equal(CaseExportSections.Excluded.Keys, gaps["records_not_exported"]);
    }

    [Theory]
    [InlineData("curiosity", "Synthetic reviewer")]
    [InlineData("", "Synthetic reviewer")]
    [InlineData("payer_audit", "  ")]
    [InlineData("payer_audit", "line\nbreak")]
    public void A_release_needs_a_known_purpose_and_a_recipient(string purpose, string recipient) =>
        Assert.ThrowsAny<ArgumentException>(() =>
            Build(release: new(purpose, recipient, "REVIEWER-1")));

    [Fact]
    public void A_recipient_has_a_length_limit()
    {
        Build(release: Release with { Recipient = new string('x', 200) });
        Assert.ThrowsAny<ArgumentException>(() =>
            Build(release: Release with { Recipient = new string('x', 201) }));
    }

    [Fact]
    public void An_unknown_section_is_refused_instead_of_dropped() =>
        Assert.Throws<InvalidDataException>(() =>
            Build([Record("surprise", "X", new { })]));

    [Fact]
    public void Legal_hold_does_not_change_the_retention_deadline()
    {
        var packet = Build([], legalHold: true);

        Assert.True(packet.Manifest.LegalHold);
        Assert.Equal(At.AddYears(6), packet.Manifest.RetainUntil);
    }

    [Fact]
    public void Retention_planner_suppresses_legal_hold_disposition()
    {
        var held = AuditRetentionPlanner.Plan("CASE-1", At.AddYears(-1), true, At);
        var expired = AuditRetentionPlanner.Plan("CASE-2", At.AddYears(-1), false, At);

        Assert.Equal("legal_hold", held.Disposition);
        Assert.Equal("eligible_for_review", expired.Disposition);
    }

    [Fact]
    public void An_untouched_packet_verifies()
    {
        var packet = Build();
        Assert.Equal(packet.Manifest.ManifestSha256,
            AuditExportVerifier.Verify(packet.Data, packet.ManifestBytes).ManifestSha256);
    }

    [Theory]
    [InlineData("payer_audit", "legal_request")]
    [InlineData("Synthetic payer audit team", "Somebody else")]
    [InlineData("\"recordCount\":9", "\"recordCount\":8")]
    public void A_changed_manifest_is_refused(string original, string replacement)
    {
        var packet = Build();
        var changed = Encoding.UTF8.GetString(packet.ManifestBytes).Replace(original, replacement);

        Assert.NotEqual(Encoding.UTF8.GetString(packet.ManifestBytes), changed);
        Assert.Throws<InvalidDataException>(() =>
            AuditExportVerifier.Verify(packet.Data, Encoding.UTF8.GetBytes(changed)));
    }

    [Fact]
    public void Changed_records_are_refused()
    {
        var packet = Build();
        Assert.Throws<InvalidDataException>(() => AuditExportVerifier.Verify(
            [.. packet.Data, .. "tampered\n"u8], packet.ManifestBytes));
    }
}
