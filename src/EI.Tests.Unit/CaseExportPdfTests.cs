using System.Text.Json;
using EI.Data;
using EI.Export;
using UglyToad.PdfPig;
using Xunit;

namespace EI.Tests.Unit;

public sealed class CaseExportPdfTests
{
    private static CaseExportRecord Record(string section, string id, object value) =>
        new(section, id, JsonSerializer.SerializeToElement(value));

    private static AuditExportPacket Build(params CaseExportRecord[] records) =>
        AuditExportPacketBuilder.Build("0123456789abcdef", "AGY-A", "CASE-1",
            new("payer_audit", "Synthetic payer", "REVIEWER-1"), records,
            [new("BLOB-1", "originals", "text/plain", [1, 2, 3])], CaseExportPdf.Render,
            new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

    private static readonly CaseExportRecord[] Records =
    [
        Record("case", "CASE-1", new { id = "CASE-1", status = "closed", ei_number = (string?)null }),
        Record("contact", "E01", new
        {
            id = "E01", case_id = "CASE-1", source_blob_id = "BLOB-1",
            papone_json = new { nextSteps = "Call Zoë Żółć", facts = new[] { new { text = "First fact" } } }
        }),
        Record("document", "BLOB-1", new { id = "BLOB-1" }),
        Record("billing_line", "L01", new { id = "L01", service_date = "2026-10-27", child_id = "CHD-1" }),
        Record("billing_revision", "L01", new { line_id = "L01", revision = 1, state = "Calculated", units = 1 }),
        Record("billing_revision", "L01", new { line_id = "L01", revision = 2, state = "Reconciled", units = 2 }),
        Record("billing_evidence", "EV-1", new { id = "EV-1", payload = new { lineId = "L01", eventIds = new[] { "E01" } } }),
        Record("audit_entry", "000000000001", new { sequence = 1, action = "case_read", actor_id = "OSC-1" })
    ];

    // Words are joined without spaces, because a PDF stores their positions only.
    private static string[] Pages(PdfDocument pdf) =>
        [.. pdf.GetPages().Select(p => string.Concat(p.GetWords().Select(w => w.Text)))];

    private static PdfDocument Open(AuditExportPacket packet) =>
        PdfDocument.Open(packet.Files.Single(x => x.Name == "index.pdf").Bytes);

    [Fact]
    public void It_states_the_release_gaps_files_and_every_record()
    {
        var packet = Build(Records);
        using var pdf = Open(packet);
        var text = string.Concat(Pages(pdf));

        foreach (var expected in new[]
        {
            "Payeraudit", "Syntheticpayer", "REVIEWER-1", "2026-12-2012:00:00UTC", "Contents", "Gaps",
            "Nextsteps", "CallZoëŻółć", "Firstfact", "originals/001-BLOB-1.txt", "Caseread", "OSC-1"
        })
            Assert.Contains(expected, text);
        Assert.Contains(packet.Manifest.Files.Single(x => x.Name == "records.ndjson").Sha256, text);
        Assert.DoesNotContain("Einumber", text);
        Assert.DoesNotContain(packet.Manifest.Gaps, x => x.Code == "letters_not_shown_in_pdf");
    }

    [Fact]
    public void The_contents_name_the_page_where_a_section_starts()
    {
        using var pdf = Open(Build(Records));
        var pages = Pages(pdf);
        var page = Array.FindIndex(pages, x => x.Contains("Contact(1)E01")) + 1;

        Assert.True(page > 1);
        Assert.Matches($@"Contact\(1\)\.*{page}(?!\d*\.)", pages[0]);
        Assert.True(pdf.TryGetBookmarks(out var bookmarks));
        Assert.Contains("Contact (1)", bookmarks.GetNodes().Select(x => x.Title));
        Assert.Contains("E01", bookmarks.GetNodes().Select(x => x.Title));
    }

    [Fact]
    public void A_billing_line_leads_to_its_latest_state_and_its_records()
    {
        using var pdf = Open(Build(Records));
        var pages = Pages(pdf);
        var guide = pages.First(x => x.Contains("Lateststate"));

        Assert.Contains("LateststateReconciled", guide);
        Assert.Contains("Units2", guide);
        Assert.Contains("Billingrevision:1,Calculated", guide);
        Assert.Contains("Billingevidence:EV-1", guide);
        Assert.Contains("Contact:E01", guide);
        // The evidence names the contact, so it links to it.
        Assert.Matches(@"Eventids1E01\(page\d+\)", string.Concat(pages));
        Assert.Matches(@"SourceblobidBLOB-1\(page\d+\)", string.Concat(pages));
    }

    [Fact]
    public void Revisions_of_a_billing_line_are_in_order()
    {
        using var pdf = Open(Build([Records[3], .. Enumerable.Range(1, 11).Select(i =>
            Record("billing_revision", "L01", new { line_id = "L01", state = $"S{i}", revision = i }))]));
        var guide = Pages(pdf).First(x => x.Contains("Lateststate"));

        Assert.Contains("LateststateS11", guide);
        Assert.True(guide.IndexOf("Billingrevision:2,S2", StringComparison.Ordinal) <
            guide.IndexOf("Billingrevision:10,S10", StringComparison.Ordinal));
    }

    [Fact]
    public void Letters_without_a_glyph_are_marked_and_reported()
    {
        var packet = Build([.. Records, Record("person", "P1", new { id = "P1", name = "Li 李小龙 Иван" })]);
        using var pdf = Open(packet);

        Assert.Contains("Li[?]Иван", string.Concat(Pages(pdf)));
        Assert.Equal(["person/P1"], packet.Manifest.Gaps.Single(x => x.Code == "letters_not_shown_in_pdf").Items);
    }

    [Theory]
    [InlineData("W")]
    [InlineData("a")]
    [InlineData("Ж")]
    public void A_very_long_word_stays_on_the_page(string letter)
    {
        using var pdf = Open(Build(Record("person", "P1", new { id = "P1", note = string.Concat(Enumerable.Repeat(letter, 500)) })));
        var letters = pdf.GetPages().SelectMany(p => p.Letters.Select(l => (Letter: l, p.Width))).ToArray();

        Assert.True(letters.Count(x => x.Letter.Value == letter) >= 500);
        Assert.All(letters, x => Assert.InRange(x.Letter.EndBaseLine.X, 0, x.Width - 50));
    }

    [Fact]
    public void An_empty_case_still_gives_a_pdf()
    {
        using var pdf = Open(Build());
        Assert.True(pdf.NumberOfPages >= 1);
    }

    [Theory]
    [InlineData("a\nb\tc", "a b c", true)]
    [InlineData("e\u0301", "é", true)]
    [InlineData("👍🏽 ok", "[?] ok", false)]
    public void Text_is_prepared_for_the_page(string value, string expected, bool complete) =>
        Assert.Equal((expected, complete), CaseExportPdf.Showable(value));
}
