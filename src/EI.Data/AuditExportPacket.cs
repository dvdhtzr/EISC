using System.Text;
using System.Text.Json;
using EI.Shared;

namespace EI.Data;

/// Deterministic M7 audit packet material. It contains hashes and attribution,
/// never case-document contents or model prompts.
public sealed record AuditExportEntry(
    long Sequence,
    string Id,
    string ActorId,
    string Purpose,
    string Action,
    string TargetKind,
    string TargetId,
    DateTimeOffset At,
    string RequestHash,
    string? PrevHash,
    string EntryHash);

public sealed record AuditExportManifest(
    string Contract,
    string AgencyId,
    string CaseId,
    string Purpose,
    DateTimeOffset CreatedAt,
    DateTimeOffset RetainUntil,
    bool LegalHold,
    int EntryCount,
    string JsonlSha256,
    string ManifestSha256);

public sealed record AuditExportPacket(
    AuditExportManifest Manifest,
    string Jsonl,
    byte[] ManifestBytes);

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

public static class AuditExportVerifier
{
    public static void Verify(AuditExportPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var jsonlBytes = Encoding.UTF8.GetBytes(packet.Jsonl);
        if (ContentHash.Sha256(jsonlBytes) != packet.Manifest.JsonlSha256)
            throw new InvalidDataException("Audit export JSONL hash mismatch.");

        var manifest = JsonSerializer.Deserialize<AuditExportManifest>(
            packet.ManifestBytes, AuditExportPacketBuilder.Json) ??
            throw new InvalidDataException("Audit export manifest is invalid.");
        if (manifest != packet.Manifest)
            throw new InvalidDataException("Audit export manifest mismatch.");
    }
}

public static class AuditExportPacketBuilder
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static AuditExportPacket Build(
        string agencyId,
        string caseId,
        IReadOnlyCollection<AuditExportEntry> entries,
        DateTimeOffset createdAt,
        bool legalHold = false,
        int retentionYears = 6)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        if (retentionYears < 1) throw new ArgumentOutOfRangeException(nameof(retentionYears));

        var ordered = entries.OrderBy(x => x.Sequence).ToArray();
        var jsonl = string.Join("\n", ordered.Select(x => JsonSerializer.Serialize(x, Json))) +
            (ordered.Length == 0 ? "" : "\n");
        var jsonlBytes = Encoding.UTF8.GetBytes(jsonl);
        var jsonlHash = ContentHash.Sha256(jsonlBytes);
        var retainUntil = createdAt.AddYears(retentionYears);
        var unsigned = new
        {
            contract = "eisc.audit-export.v1",
            agencyId, caseId, purpose = "parent_inspection",
            createdAt, retainUntil, legalHold,
            entryCount = ordered.Length, jsonlSha256 = jsonlHash
        };
        var unsignedBytes = JsonSerializer.SerializeToUtf8Bytes(unsigned, Json);
        var manifestHash = ContentHash.Sha256(unsignedBytes);
        var manifest = new AuditExportManifest(
            "eisc.audit-export.v1", agencyId, caseId, "parent_inspection",
            createdAt, retainUntil, legalHold, ordered.Length, jsonlHash, manifestHash);
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        return new AuditExportPacket(manifest, jsonl, manifestBytes);
    }
}
