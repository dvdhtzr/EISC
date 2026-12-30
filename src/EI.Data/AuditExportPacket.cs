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

public sealed record AuditExportPacket(
    AuditExportManifest Manifest, byte[] Data, byte[] ManifestBytes);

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
    /// Returns the manifest only if it is unchanged and describes exactly this data.
    public static AuditExportManifest Verify(byte[] data, byte[] manifestBytes)
    {
        ArgumentNullException.ThrowIfNull(data);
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

        if (manifest.Files is not [var file] ||
            file.Bytes != data.LongLength ||
            file.Sha256 != ContentHash.Sha256(data))
            throw new InvalidDataException("Audit export data hash mismatch.");

        return manifest;
    }
}

/// Builds the packet from records that were already authorized and read. The
/// same records and release always give the same bytes.
public static class AuditExportPacketBuilder
{
    public const string Contract = "eisc.audit-export.v2";
    public const string DataFile = "records.ndjson";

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
        DateTimeOffset createdAt,
        bool legalHold = false,
        int retentionYears = 6)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportId);
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        ArgumentNullException.ThrowIfNull(records);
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

        var (manifest, bytes) = Seal(new AuditExportManifest(
            Contract, exportId, agencyId, caseId,
            release.Purpose, release.Recipient, release.PreparedBy,
            createdAt.ToUniversalTime(), createdAt.ToUniversalTime().AddYears(retentionYears),
            legalHold, ordered.Length,
            [new(DataFile, "application/x-ndjson", data.LongLength,
                ordered.Length, ContentHash.Sha256(data))],
            sections, Gaps(ordered.Select(x => x.Record).ToArray(), sections), ""));

        return new AuditExportPacket(manifest, data, bytes);
    }

    internal static (AuditExportManifest Manifest, byte[] Bytes) Seal(AuditExportManifest manifest)
    {
        var hash = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(
            manifest with { ManifestSha256 = "" }, Json));
        var signed = manifest with { ManifestSha256 = hash };
        return (signed, JsonSerializer.SerializeToUtf8Bytes(signed, Json));
    }

    private static AuditExportGap[] Gaps(
        CaseExportRecord[] records, AuditExportSection[] sections)
    {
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
            new("indexed_pdf_not_enclosed",
                "This packet has no indexed PDF.", []),
            new("original_documents_not_enclosed",
                "The files themselves are not enclosed. Each is listed with its SHA-256.",
                Ids("document")),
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

        return [.. gaps.Where(x => x.Items.Count > 0 || x.Code == "indexed_pdf_not_enclosed")];
    }

    private static string? Text(CaseExportRecord record, string name) =>
        record.Record.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
