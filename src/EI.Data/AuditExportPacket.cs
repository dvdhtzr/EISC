using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EI.Shared;

namespace EI.Data;

/// One record of the case, as it is stored.
public sealed record CaseExportRecord(string Section, string Id, JsonElement Record);

/// Why the packet is released, to whom, and who prepared it.
public sealed record AuditExportRelease(string Purpose, string Recipient, string PreparedBy);

public sealed record AuditExportFile(
    string Name, string ContentType, long Bytes, int Records, string Sha256);

public sealed record AuditExportSection(string Name, int Records);

/// Something a reviewer could expect that is missing or not finished.
public sealed record AuditExportGap(string Code, string Detail, IReadOnlyList<string> Items);

/// ManifestSha256 is the hash of this manifest with an empty ManifestSha256.
public sealed record AuditExportManifest(
    string Contract,
    string ExportId,
    string AgencyId,
    string CaseId,
    string Purpose,
    string Recipient,
    string PreparedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset RetainUntil,
    bool LegalHold,
    int RecordCount,
    IReadOnlyList<AuditExportFile> Files,
    IReadOnlyList<AuditExportSection> Sections,
    IReadOnlyList<AuditExportGap> Gaps,
    string ManifestSha256);

/// A stored document of the case. Bucket is where the document store keeps it.
public sealed record AuditExportOriginal(
    string DocumentId, string Bucket, string ContentType, byte[] Content);

/// The PDF, and the records with letters that the PDF cannot show.
public sealed record AuditExportIndex(byte[] Pdf, IReadOnlyList<string> UnshownText);

/// Draws the PDF. The manifest it gets does not list the PDF itself yet.
public delegate AuditExportIndex AuditExportIndexRenderer(
    AuditExportManifest manifest, IReadOnlyList<CaseExportRecord> records);

/// One file of the packet. Bucket is empty until the file is stored.
public sealed record AuditExportContent(string Name, string ContentType, string? Bucket, byte[] Bytes);

public sealed record AuditExportPacket(
    AuditExportManifest Manifest, IReadOnlyList<AuditExportContent> Files, byte[] ManifestBytes);

public sealed record RetentionDisposition(
    string CaseId,
    DateTimeOffset RetainUntil,
    bool LegalHold,
    string Disposition);

public static class AuditRetentionPlanner
{
    public static RetentionDisposition Plan(
        string caseId,
        DateTimeOffset retainUntil,
        bool legalHold,
        DateTimeOffset asOf)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        return new RetentionDisposition(
            caseId, retainUntil, legalHold,
            legalHold ? "legal_hold" :
            retainUntil <= asOf ? "eligible_for_review" : "retain");
    }
}

public static class AuditExportPurposes
{
    public const int MaximumRecipientLength = 200;

    public static readonly IReadOnlyList<string> All =
    [
        "payer_audit", "program_monitoring", "internal_review",
        "parent_inspection", "legal_request"
    ];

    /// Returns the release with a trimmed recipient, or refuses it.
    public static AuditExportRelease Require(AuditExportRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentException.ThrowIfNullOrWhiteSpace(release.PreparedBy);
        ArgumentException.ThrowIfNullOrWhiteSpace(release.Recipient);

        if (!All.Contains(release.Purpose, StringComparer.Ordinal))
            throw new ArgumentException("Unknown release purpose.");

        var recipient = release.Recipient.Trim();
        if (recipient.Length > MaximumRecipientLength || recipient.Any(char.IsControl))
            throw new ArgumentException("Invalid release recipient.");

        return release with { Recipient = recipient };
    }
}

public static class AuditExportVerifier
{
    /// Returns the manifest only if it is unchanged and describes exactly these files.
    public static AuditExportManifest Verify(
        IReadOnlyDictionary<string, byte[]> files, byte[] manifestBytes)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(manifestBytes);

        AuditExportManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<AuditExportManifest>(
                manifestBytes, AuditExportPacketBuilder.Json);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Audit export manifest is invalid.", error);
        }

        if (manifest is null ||
            !AuditExportPacketBuilder.Seal(manifest).Bytes.AsSpan().SequenceEqual(manifestBytes))
            throw new InvalidDataException("Audit export manifest mismatch.");

        if (manifest.Files.Count != files.Count ||
            manifest.Files.DistinctBy(x => x.Name).Count() != files.Count ||
            manifest.Files.Any(file => !files.TryGetValue(file.Name, out var bytes) ||
                file.Bytes != bytes.LongLength || file.Sha256 != ContentHash.Sha256(bytes)))
            throw new InvalidDataException("Audit export file hash mismatch.");

        return manifest;
    }
}

/// Builds the packet from records that were already authorized and read. The
/// same records and release always give the same data file.
public static class AuditExportPacketBuilder
{
    public const string Contract = "eisc.audit-export.v3";
    public const string DataFile = "records.ndjson";
    public const string IndexFile = "index.pdf";
    public const string OriginalsFolder = "originals/";

    private static readonly string[] SettledBilling = ["Reconciled", "Closed"];

    // Names keep their letters. The files are data and are never put into HTML.
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static AuditExportPacket Build(
        string exportId,
        string agencyId,
        string caseId,
        AuditExportRelease release,
        IReadOnlyCollection<CaseExportRecord> records,
        IReadOnlyCollection<AuditExportOriginal> originals,
        AuditExportIndexRenderer renderIndex,
        DateTimeOffset createdAt,
        bool legalHold = false,
        int retentionYears = 6)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportId);
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(originals);
        ArgumentNullException.ThrowIfNull(renderIndex);
        ArgumentOutOfRangeException.ThrowIfLessThan(retentionYears, 1);
        release = AuditExportPurposes.Require(release);

        var order = CaseExportSections.Included.Keys
            .Select((name, index) => (name, index))
            .ToDictionary(x => x.name, x => x.index, StringComparer.Ordinal);

        if (records.FirstOrDefault(x => !order.ContainsKey(x.Section)) is { } unknown)
            throw new InvalidDataException("Unknown export section: " + unknown.Section);

        var ordered = records
            .Select(x => (Record: x, Line: JsonSerializer.Serialize(x, Json)))
            .OrderBy(x => order[x.Record.Section])
            .ThenBy(x => x.Record.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Line, StringComparer.Ordinal)
            .ToArray();

        var data = Encoding.UTF8.GetBytes(string.Concat(ordered.Select(x => x.Line + "\n")));
        var sections = CaseExportSections.Included.Keys
            .Select(name => new AuditExportSection(
                name, records.Count(x => x.Section == name))).ToArray();

        var sorted = ordered.Select(x => x.Record).ToArray();
        AuditExportContent[] files =
        [
            new(DataFile, "application/x-ndjson", null, data),
            .. originals.OrderBy(x => x.DocumentId, StringComparer.Ordinal).Select((x, index) =>
                new AuditExportContent(OriginalName(index + 1, x), x.ContentType, x.Bucket, x.Content))
        ];

        var draft = new AuditExportManifest(
            Contract, exportId, agencyId, caseId,
            release.Purpose, release.Recipient, release.PreparedBy,
            createdAt.ToUniversalTime(), createdAt.ToUniversalTime().AddYears(retentionYears),
            legalHold, ordered.Length,
            [.. files.Select(x => Describe(x, x.Name == DataFile ? ordered.Length : 0))],
            sections, Gaps(sorted, sections, originals), "");

        var index = renderIndex(draft, sorted);
        var pdf = new AuditExportContent(IndexFile, "application/pdf", null, index.Pdf);
        var (manifest, bytes) = Seal(draft with
        {
            Files = [Describe(pdf, ordered.Length), .. draft.Files],
            Gaps = index.UnshownText.Count == 0 ? draft.Gaps :
            [
                .. draft.Gaps, new("letters_not_shown_in_pdf",
                    "The PDF cannot show some letters of these records. The data file has them.",
                    index.UnshownText)
            ]
        });

        return new AuditExportPacket(manifest, [pdf, .. files], bytes);
    }

    private static AuditExportFile Describe(AuditExportContent file, int records) =>
        new(file.Name, file.ContentType, file.Bytes.LongLength, records, ContentHash.Sha256(file.Bytes));

    // The number keeps names different after unsafe characters are replaced.
    private static string OriginalName(int number, AuditExportOriginal original)
    {
        var id = new string([.. original.DocumentId.Take(80).Select(c =>
            char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')]);
        var extension = original.ContentType.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "application/pdf" => ".pdf",
            "text/plain" => ".txt",
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/tiff" => ".tif",
            "application/json" => ".json",
            _ => ".bin"
        };
        return $"{OriginalsFolder}{number:000}-{id}{extension}";
    }

    /// Adds the hash of the manifest itself.
    public static (AuditExportManifest Manifest, byte[] Bytes) Seal(AuditExportManifest manifest)
    {
        var hash = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(
            manifest with { ManifestSha256 = "" }, Json));
        var signed = manifest with { ManifestSha256 = hash };
        return (signed, JsonSerializer.SerializeToUtf8Bytes(signed, Json));
    }

    private static AuditExportGap[] Gaps(
        CaseExportRecord[] records, AuditExportSection[] sections,
        IReadOnlyCollection<AuditExportOriginal> originals)
    {
        var enclosed = originals.Select(x => x.DocumentId).ToHashSet(StringComparer.Ordinal);

        string[] Ids(string section, Func<CaseExportRecord, bool>? where = null) =>
            [.. records.Where(x => x.Section == section && (where is null || where(x)))
                .Select(x => x.Id).Distinct(StringComparer.Ordinal)];

        // A line is unsettled by its latest state, not by an earlier one.
        var unsettled = records.Where(x => x.Section == "billing_revision")
            .GroupBy(x => x.Id, StringComparer.Ordinal)
            .Where(x => !SettledBilling.Contains(Text(
                x.MaxBy(r => r.Record.GetProperty("revision").GetInt32())!, "state")))
            .Select(x => x.Key).ToArray();

        AuditExportGap[] gaps =
        [
            new("original_documents_not_enclosed",
                "These files are missing, damaged, or too large for the packet. " +
                "Each is listed with its SHA-256.",
                Ids("document", x => !enclosed.Contains(x.Id))),
            new("open_tasks", "These tasks were still open.",
                Ids("task", x => Text(x, "status") == "open")),
            new("unsettled_billing_lines",
                "These billing lines were not reconciled or closed.", unsettled),
            new("sections_without_records", "EISC holds no such records for this case.",
                [.. sections.Where(x => x.Records == 0).Select(x => x.Name)]),
            new("records_not_exported",
                string.Join(" ", CaseExportSections.Excluded.Values.Distinct()),
                [.. CaseExportSections.Excluded.Keys])
        ];

        return [.. gaps.Where(x => x.Items.Count > 0)];
    }

    private static string? Text(CaseExportRecord record, string name) =>
        record.Record.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
