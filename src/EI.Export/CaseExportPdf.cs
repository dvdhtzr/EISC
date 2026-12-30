using System.Globalization;
using System.Text;
using System.Text.Json;
using EI.Data;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace EI.Export;

/// <summary>
/// Draws the indexed PDF of a case export: contents with page numbers, gaps, files,
/// a guide from each billing line to its records, and every record. A value that
/// names another record of the packet is followed by a link to its page.
/// </summary>
public static class CaseExportPdf
{
    private const string Contents = "contents";
    private const int LongestWord = 64;
    private const int LongestWideWord = 40;

    // These name the case or the agency on nearly every record.
    private static readonly HashSet<string> Unlinked =
        new(["id", "case_id", "agency_id", "caseId", "agencyId"], StringComparer.Ordinal);

    // PDFsharp keeps its fonts in shared state, so one PDF is drawn at a time.
    private static readonly Lock Drawing = new();

    static CaseExportPdf() => GlobalFontSettings.UseWindowsFontsUnderWindows = true;

    public static AuditExportIndex Render(
        AuditExportManifest manifest, IReadOnlyList<CaseExportRecord> records)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(records);
        return new Drawer(manifest, records).Draw();
    }

    /// Replaces letters that the PDF's font may not have, and says whether it did.
    internal static (string Text, bool Complete) Showable(string value)
    {
        var text = new StringBuilder();
        var complete = true;
        var skipped = false;
        var word = 0;
        var wide = false;

        foreach (var rune in value.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                text.Append(' ');
                (word, wide, skipped) = (0, false, false);
                continue;
            }
            if (!HasGlyph(rune.Value))
            {
                if (!skipped) text.Append("[?]");
                (complete, skipped) = (false, true);
                continue;
            }

            // A line only breaks at a space, so a very long word would leave the page.
            wide |= !char.IsAsciiHexDigitLower((char)rune.Value) && rune.Value is not ('-' or '_' or '.');
            if (word >= (wide ? LongestWideWord : LongestWord))
            {
                text.Append(' ');
                (word, wide) = (0, false);
            }
            text.Append(rune.ToString());
            (word, skipped) = (word + 1, false);
        }

        return (text.ToString(), complete);
    }

    private static bool HasGlyph(int c) =>
        c is >= 0x20 and <= 0x24F or >= 0x384 and <= 0x3CE or >= 0x400 and <= 0x4FF
            or >= 0x1E00 and <= 0x1EF9 or >= 0x2010 and <= 0x2015 or >= 0x2018 and <= 0x201E
            or >= 0x2020 and <= 0x2022 or 0x2026 or 0x2030 or 0x2032 or 0x2033 or 0x2039 or 0x203A
            or 0x20AC or 0x2122 or >= 0x2190 and <= 0x2193 or 0x2212 or 0x2260 or 0x2264 or 0x2265;

    private sealed class Drawer
    {
        private readonly AuditExportManifest _manifest;
        private readonly IReadOnlyList<CaseExportRecord> _records;
        private readonly Dictionary<string, string> _pages = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _unshown = new(StringComparer.Ordinal);
        private readonly Section _body;
        private readonly Document _document = new();
        private string? _current;

        public Drawer(AuditExportManifest manifest, IReadOnlyList<CaseExportRecord> records)
        {
            (_manifest, _records) = (manifest, records);

            // The first section that has an ID explains it best. Audit entries and
            // other records with only a number are not link targets.
            for (var i = 0; i < records.Count; i++)
                if (records[i].Id.Length >= 3 && !records[i].Id.All(char.IsAsciiDigit))
                    _pages.TryAdd(records[i].Id, Bookmark(i));

            Styles();
            _body = _document.AddSection();
            _body.PageSetup.PageFormat = PageFormat.Letter;
            _body.PageSetup.LeftMargin = _body.PageSetup.RightMargin = Unit.FromCentimeter(2);
            _body.PageSetup.TopMargin = _body.PageSetup.BottomMargin = Unit.FromCentimeter(2);
        }

        public AuditExportIndex Draw()
        {
            var footer = _body.Footers.Primary.AddParagraph();
            footer.Style = "Small";
            footer.AddText(Show($"Case {_manifest.CaseId} · export {_manifest.ExportId[..Math.Min(12, _manifest.ExportId.Length)]} · page "));
            footer.AddPageField();
            footer.AddText(" of ");
            footer.AddNumPagesField();

            Cover();
            Gaps();
            Files();
            BillingLines();
            foreach (var section in _manifest.Sections.Where(x => x.Records > 0)) Records(section);

            lock (Drawing)
            {
                var renderer = new PdfDocumentRenderer { Document = _document };
                renderer.RenderDocument();
                using var stream = new MemoryStream();
                renderer.PdfDocument.Save(stream, false);
                return new(stream.ToArray(), [.. _unshown]);
            }
        }

        private void Styles()
        {
            _document.Info.Title = "Case record export";
            _document.Info.Author = "EISC";

            var normal = _document.Styles[StyleNames.Normal]!;
            normal.Font.Name = "Arial";
            normal.Font.Size = 9;
            normal.ParagraphFormat.SpaceAfter = 3;

            void Heading(string name, double size, double before)
            {
                var style = _document.Styles[name]!;
                style.Font.Size = size;
                style.Font.Bold = true;
                style.ParagraphFormat.SpaceBefore = before;
                style.ParagraphFormat.SpaceAfter = 4;
                style.ParagraphFormat.KeepWithNext = true;
            }
            Heading(StyleNames.Heading1, 14, 16);
            Heading(StyleNames.Heading2, 10, 9);

            _document.Styles.AddStyle("Title", StyleNames.Normal).Font.Size = 20;
            _document.Styles["Title"]!.Font.Bold = true;
            _document.Styles.AddStyle("Small", StyleNames.Normal).Font.Size = 8;

            var field = _document.Styles.AddStyle("Field", StyleNames.Normal).ParagraphFormat;
            field.LeftIndent = Unit.FromCentimeter(5);
            field.FirstLineIndent = Unit.FromCentimeter(-5);
            field.TabStops.AddTabStop(Unit.FromCentimeter(5));
            field.SpaceAfter = 1;

            var listed = _document.Styles.AddStyle("Listed", StyleNames.Normal).ParagraphFormat;
            listed.TabStops.AddTabStop(Unit.FromCentimeter(17.5), TabAlignment.Right, TabLeader.Dots);
            listed.SpaceAfter = 1;
        }

        private void Cover()
        {
            _body.AddParagraph(Show($"Case record export: {_manifest.CaseId}"), "Title");
            Field("Purpose", Label(_manifest.Purpose));
            Field("Recipient", _manifest.Recipient);
            Field("Prepared by", _manifest.PreparedBy);
            Field("Prepared at", Time(_manifest.CreatedAt));
            Field("Keep until", Time(_manifest.RetainUntil) + (_manifest.LegalHold ? ", legal hold" : ""));
            Field("Records", _manifest.RecordCount.ToString(CultureInfo.InvariantCulture));
            Field("Export", _manifest.ExportId);

            var note = _body.AddParagraph(
                "Empty fields are left out here. The data file " + AuditExportPacketBuilder.DataFile +
                " has every field exactly as it is stored. The mark [?] stands for letters that this PDF " +
                "cannot show. Times are in UTC.");
            note.Format.SpaceBefore = 8;

            var title = Heading("Contents", Contents);
            title.Format.OutlineLevel = OutlineLevel.BodyText;
            Listed("Gaps", "gaps");
            Listed("Files", "files");
            if (Lines().Length > 0) Listed("Billing lines and their records", "lines");
            foreach (var section in _manifest.Sections.Where(x => x.Records > 0))
                Listed($"{Label(section.Name)} ({section.Records})", "section-" + section.Name);
        }

        private void Gaps()
        {
            Heading("Gaps", "gaps", newPage: true);
            if (_manifest.Gaps.Count == 0) _body.AddParagraph("No gaps were found.");
            foreach (var gap in _manifest.Gaps)
            {
                _body.AddParagraph(Show(Label(gap.Code)), StyleNames.Heading2)
                    .Format.OutlineLevel = OutlineLevel.BodyText;
                _body.AddParagraph(Show(gap.Detail));
                foreach (var item in gap.Items)
                {
                    var known = gap.Code is "sections_without_records" or "records_not_exported";
                    var line = _body.AddParagraph(Show("• " + (known ? Label(item) : item)));
                    line.Format.SpaceAfter = 1;
                    if (!known) Link(line, item);
                }
            }
        }

        private void Files()
        {
            Heading("Files", "files");
            _body.AddParagraph("This packet holds these files and this PDF. The manifest lists the hash of this PDF.");
            foreach (var file in _manifest.Files)
            {
                _body.AddParagraph(Show(file.Name), StyleNames.Heading2)
                    .Format.OutlineLevel = OutlineLevel.BodyText;
                Field("Size", file.Bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes");
                Field("SHA-256", file.Sha256);
            }
        }

        private CaseExportRecord[] Lines() => [.. _records.Where(x => x.Section == "billing_line")];

        // Starts at a claim and points to everything recorded about it.
        private void BillingLines()
        {
            var lines = Lines();
            if (lines.Length == 0) return;

            Heading("Billing lines and their records", "lines", newPage: true);
            var values = _records.Select(x => Flatten(x.Record, "", "")
                .Select(v => v.Value).ToHashSet(StringComparer.Ordinal)).ToArray();
            foreach (var line in lines)
            {
                var latest = _records.Where(x => x.Section == "billing_revision" && x.Id == line.Id)
                    .MaxBy(x => Number(x.Record, "revision"));
                Linked(_body.AddParagraph(Show(line.Id), StyleNames.Heading2), line.Id)
                    .Format.OutlineLevel = OutlineLevel.BodyText;
                Field("Service date", Text(line.Record, "service_date"));
                if (latest is not null)
                {
                    Field("Latest state", Text(latest.Record, "state"));
                    Field("Units", Text(latest.Record, "units"));
                    Field("Amount", Text(latest.Record, "amount"));
                }

                var about = Enumerable.Range(0, _records.Count)
                    .Where(i => _records[i].Section is not ("billing_line" or "audit_entry") &&
                        (_records[i].Id == line.Id || values[i].Contains(line.Id))).ToArray();
                // The data file sorts revisions as text, so 10 comes before 2 there.
                foreach (var i in about.Where(i => _records[i].Section == "billing_revision")
                    .OrderBy(i => Number(_records[i].Record, "revision")))
                    Listed($"Billing revision: {Text(_records[i].Record, "revision")}, " +
                        Text(_records[i].Record, "state"), Bookmark(i));
                foreach (var i in about.Where(i => _records[i].Section != "billing_revision"))
                    Listed($"{Label(_records[i].Section)}: {_records[i].Id}", Bookmark(i));

                // The contacts that those records count or leave out.
                var named = about.SelectMany(i => values[i]).ToHashSet(StringComparer.Ordinal);
                for (var i = 0; i < _records.Count; i++)
                    if (_records[i].Section == "contact" && !about.Contains(i) && named.Contains(_records[i].Id))
                        Listed($"Contact: {_records[i].Id}", Bookmark(i));

                // The records that the line itself rests on.
                foreach (var (_, value) in Flatten(line.Record, "", ""))
                    if (value != line.Id && value != _manifest.CaseId && _pages.TryGetValue(value, out var page))
                        Listed($"{Label(_records[Index(page)].Section)}: {value}", page);
            }
        }

        private void Records(AuditExportSection section)
        {
            Heading($"{Label(section.Name)} ({section.Records})", "section-" + section.Name);
            for (var i = 0; i < _records.Count; i++)
            {
                var record = _records[i];
                if (record.Section != section.Name) continue;
                _current = $"{record.Section}/{record.Id}";

                if (section.Name == "audit_entry")
                {
                    AuditEntry(record.Record, i);
                    continue;
                }

                _body.AddParagraph(Show(record.Id), StyleNames.Heading2).AddBookmark(Bookmark(i));
                foreach (var (name, value) in Flatten(record.Record, "", ""))
                {
                    if (name.Key == "id" && value == record.Id) continue;
                    var paragraph = Field(name.Label, value);
                    if (!Unlinked.Contains(name.Key) && value != record.Id) Link(paragraph, value);
                }
            }
            _current = null;
        }

        private void AuditEntry(JsonElement entry, int index)
        {
            var line = _body.AddParagraph(Show(
                $"{Text(entry, "sequence")} · {Text(entry, "at")} · {Text(entry, "actor_id")} · " +
                $"{Label(Text(entry, "action"))} · {Label(Text(entry, "target_kind"))} {Text(entry, "target_id")}"), "Small");
            line.Format.SpaceAfter = 1;
            line.AddBookmark(Bookmark(index));
        }

        private Paragraph Heading(string text, string bookmark, bool newPage = false)
        {
            var heading = _body.AddParagraph(Show(text), StyleNames.Heading1);
            heading.Format.PageBreakBefore = newPage;
            heading.AddBookmark(bookmark);
            return heading;
        }

        private Paragraph Field(string label, string value)
        {
            var paragraph = _body.AddParagraph("", "Field");
            paragraph.AddFormattedText(Show(label), TextFormat.Bold);
            paragraph.AddTab();
            paragraph.AddText(Show(value));
            return paragraph;
        }

        private void Listed(string text, string bookmark)
        {
            var link = _body.AddParagraph("", "Listed").AddHyperlink(bookmark, HyperlinkType.Bookmark);
            link.AddText(Show(text));
            link.AddTab();
            link.AddPageRefField(bookmark);
        }

        private void Link(Paragraph paragraph, string id) => Linked(paragraph, id);

        private Paragraph Linked(Paragraph paragraph, string id)
        {
            if (!_pages.TryGetValue(id, out var bookmark)) return paragraph;
            var link = paragraph.AddHyperlink(bookmark, HyperlinkType.Bookmark);
            link.Font.Color = Colors.DarkBlue;
            link.AddText(" (page ");
            link.AddPageRefField(bookmark);
            link.AddText(")");
            return paragraph;
        }

        private string Show(string value)
        {
            var (text, complete) = Showable(value);
            if (!complete) _unshown.Add(_current ?? "export");
            return text;
        }

        private static string Bookmark(int index) => "record-" + index.ToString(CultureInfo.InvariantCulture);
        private static int Index(string bookmark) => int.Parse(bookmark.AsSpan(7), CultureInfo.InvariantCulture);
    }

    /// Every value that is not empty, with the names that lead to it.
    private static IEnumerable<((string Key, string Label) Name, string Value)> Flatten(
        JsonElement value, string key, string label)
    {
        string Below(string name) => label.Length == 0 ? name : $"{label} / {name}";
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                    foreach (var item in Flatten(property.Value, property.Name, Below(Label(property.Name))))
                        yield return item;
                break;
            case JsonValueKind.Array:
                var number = 0;
                foreach (var element in value.EnumerateArray())
                    foreach (var item in Flatten(element, key,
                        $"{label} {(++number).ToString(CultureInfo.InvariantCulture)}".TrimStart()))
                        yield return item;
                break;
            case JsonValueKind.Null or JsonValueKind.Undefined:
                break;
            default:
                var text = value.ToString();
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    text = value.GetBoolean() ? "yes" : "no";
                if (text.Length > 0) yield return ((key, label), text);
                break;
        }
    }

    private static int Number(JsonElement value, string name) =>
        value.TryGetProperty(name, out var found) && found.TryGetInt32(out var number) ? number : 0;

    private static string Text(JsonElement value, string name) =>
        value.TryGetProperty(name, out var found) && found.ValueKind != JsonValueKind.Null
            ? found.ToString() : "not recorded";

    private static string Time(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    /// Turns "stored_name" and "storedName" into "Stored name".
    private static string Label(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
            if (c is '_' or '-') text.Append(' ');
            else if (char.IsAsciiLetterUpper(c) && text.Length > 0 && char.IsAsciiLetterLower(text[^1]))
                text.Append(' ').Append(char.ToLowerInvariant(c));
            else text.Append(c);
        if (text.Length > 0) text[0] = char.ToUpperInvariant(text[0]);
        return text.ToString();
    }
}
