using System.Text;
using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Shared;
using Npgsql;

namespace EI.Api;

public sealed record AuditExportRequest(
    string AgencyId, string ActorId, string CaseId,
    string IdempotencyKey, string Purpose, string Recipient);

public sealed record AuditExportResponse(
    string ExportId,
    string CaseId,
    string? Purpose,
    string? Recipient,
    string PreparedBy,
    DateTimeOffset CreatedAt,
    int? RecordCount,
    string RecordsSha256,
    string ManifestFileSha256,
    DateTimeOffset RetainUntil,
    bool LegalHold,
    bool Released,
    string Disposition);

public sealed record AuditExportUse(string Action, string ActorId, DateTimeOffset At);

public sealed record AuditExportItem(
    string ExportId, string? Purpose, string? Recipient, string PreparedBy,
    DateTimeOffset CreatedAt, int? RecordCount, DateTimeOffset RetainUntil,
    bool LegalHold, bool Released, bool Available, IReadOnlyList<AuditExportUse> Releases);

public sealed record AuditExportList(string CaseId, IReadOnlyList<AuditExportItem> Exports);

public sealed record AuditExportCase(string CaseId, string Status, int Exports, DateTimeOffset? LastExportAt);

public sealed record OpenedAuditExport(AuditExportManifest Manifest, IReadOnlyList<JsonElement> Records);

public sealed record AuditExportDownload(string Name, string ContentType, byte[] Bytes);

/// <summary>
/// Builds, lists, opens and downloads case exports for an assigned supervisor.
/// The database checks the assignment on every call, and every opening and
/// download is added to the audit history before any content is returned.
/// </summary>
public sealed class AuditExportService(string connectionString, WindowsFileBlobStore blobs)
{
    private const string ReceiptColumns =
        "id,case_id,purpose,recipient,actor_id,created_at,record_count,jsonl_blob_sha256," +
        "manifest_blob_sha256,retain_until,legal_hold,records_bytes,manifest_bytes,request_hash";

    private const string Uses =
        "'audit_export_opened','audit_export_records_downloaded','audit_export_manifest_downloaded'";

    private sealed record Receipt(
        string Id, string CaseId, string? Purpose, string? Recipient, string PreparedBy,
        DateTimeOffset CreatedAt, int? RecordCount, string RecordsSha256, string ManifestSha256,
        DateTimeOffset RetainUntil, bool LegalHold, long? RecordsBytes, long? ManifestBytes,
        string RequestHash);

    public Task<AuditExportResponse> WriteAsync(AuditExportRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CaseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        var release = AuditExportPurposes.Require(
            new(request.Purpose, request.Recipient, request.ActorId));

        return InTransactionAsync(request.AgencyId, async (db, tx) =>
        {
            var requestHash = Hash(new
            {
                Contract = "eisc.audit-export-request.v2",
                request.AgencyId, request.ActorId, request.CaseId, request.IdempotencyKey,
                release.Purpose, release.Recipient
            });
            var id = Hash(new
            {
                Contract = "eisc.audit-export-receipt.v1",
                agencyId = request.AgencyId, idempotencyKey = request.IdempotencyKey
            });

            // Authorized before a retained answer is given. This also takes the
            // history lock, so no change can fall between the reads below.
            await AuthorizeAsync(db, tx, request.ActorId, request.CaseId, ct);

            if (await ReadReceiptAsync(db, tx, request.AgencyId, id, ct) is { } retained)
            {
                if (retained.RequestHash != requestHash)
                    throw new InvalidOperationException("Conflicting audit export request.");
                return Response(retained, "audit_export_replay",
                    await IsReleasedAsync(db, tx, request.AgencyId, id, ct));
            }

            await using (var chain = new NpgsqlCommand("SELECT eisc_verify_audit_chain()", db, tx))
                if (await chain.ExecuteScalarAsync(ct) is not true)
                    throw new InvalidDataException("The audit history is damaged.");

            var records = new List<CaseExportRecord>();
            await using (var command = new NpgsqlCommand(
                "SELECT section,record_id,record::text FROM eisc_case_export_records(@actor,@case)", db, tx))
            {
                command.Parameters.AddWithValue("actor", request.ActorId);
                command.Parameters.AddWithValue("case", request.CaseId);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    records.Add(new(reader.GetString(0), reader.GetString(1),
                        JsonSerializer.Deserialize<JsonElement>(reader.GetString(2))));
            }

            DateTimeOffset now;
            await using (var clock = new NpgsqlCommand("SELECT clock_timestamp()", db, tx))
            await using (var reader = await clock.ExecuteReaderAsync(ct))
            {
                await reader.ReadAsync(ct);
                now = reader.GetFieldValue<DateTimeOffset>(0);
            }

            var packet = AuditExportPacketBuilder.Build(
                id, request.AgencyId, request.CaseId, release, records, now);
            AuditExportVerifier.Verify(packet.Data, packet.ManifestBytes);
            if (packet.Data.Length > WindowsFileBlobStore.MaximumBytes)
                throw new InvalidOperationException("The case is too large to export.");

            var data = await blobs.PutAsync("exports", packet.Data, "application/x-ndjson", ct);
            var manifest = await blobs.PutAsync("exports", packet.ManifestBytes, "application/json", ct);
            var receipt = new Receipt(id, request.CaseId, release.Purpose, release.Recipient,
                request.ActorId, now, packet.Manifest.RecordCount, data.Sha256, manifest.Sha256,
                packet.Manifest.RetainUntil, packet.Manifest.LegalHold,
                data.LengthBytes, manifest.LengthBytes, requestHash);

            await using (var insert = new NpgsqlCommand("""
                INSERT INTO audit_export_receipt
                  (agency_id,id,actor_id,case_id,idempotency_key,request_hash,
                   jsonl_sha256,manifest_sha256,jsonl_blob_sha256,manifest_blob_sha256,
                   retain_until,legal_hold,released,release_blocked,created_by,created_at,
                   purpose,recipient,record_count,records_bytes,manifest_bytes)
                VALUES (@agency,@id,@actor,@case,@key,@request,@data,@self,@data,@manifest,
                        @retain,@hold,false,false,@actor,@created,
                        @purpose,@recipient,@count,@databytes,@manifestbytes)
                """, db, tx))
            {
                insert.Parameters.AddWithValue("agency", request.AgencyId);
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("actor", request.ActorId);
                insert.Parameters.AddWithValue("case", request.CaseId);
                insert.Parameters.AddWithValue("key", request.IdempotencyKey);
                insert.Parameters.AddWithValue("request", requestHash);
                insert.Parameters.AddWithValue("data", data.Sha256);
                insert.Parameters.AddWithValue("self", packet.Manifest.ManifestSha256);
                insert.Parameters.AddWithValue("manifest", manifest.Sha256);
                insert.Parameters.AddWithValue("retain", receipt.RetainUntil);
                insert.Parameters.AddWithValue("hold", receipt.LegalHold);
                insert.Parameters.AddWithValue("created", now);
                insert.Parameters.AddWithValue("purpose", release.Purpose);
                insert.Parameters.AddWithValue("recipient", release.Recipient);
                insert.Parameters.AddWithValue("count", packet.Manifest.RecordCount);
                insert.Parameters.AddWithValue("databytes", data.LengthBytes);
                insert.Parameters.AddWithValue("manifestbytes", manifest.LengthBytes);
                await insert.ExecuteNonQueryAsync(ct);
            }

            await AuditAsync(db, tx, request.AgencyId, request.ActorId,
                "audit_export_built", "case", request.CaseId, requestHash, ct);
            return Response(receipt, "audit_export_built", false);
        }, ct);
    }

    public Task<IReadOnlyList<AuditExportCase>> ReadCasesAsync(
        string agencyId, string actorId, CancellationToken ct) =>
        InTransactionAsync<IReadOnlyList<AuditExportCase>>(agencyId, async (db, tx) =>
        {
            await using var command = new NpgsqlCommand("""
                SELECT c.id,c.status,count(r.id)::integer,max(r.created_at)
                FROM "case" c LEFT JOIN audit_export_receipt r ON r.agency_id=c.agency_id AND r.case_id=c.id
                WHERE c.agency_id=@agency
                  AND EXISTS (SELECT 1 FROM user_account u WHERE u.agency_id=c.agency_id AND u.id=@actor
                      AND u.disabled_at IS NULL AND 'supervisor'=ANY(u.roles))
                  AND EXISTS (SELECT 1 FROM assignment a WHERE a.agency_id=c.agency_id AND a.case_id=c.id
                      AND a.agency_user_id=@actor AND a.role='supervisor' AND a.scope='audit_export'
                      AND a."start"<=clock_timestamp() AND (a."end" IS NULL OR a."end">clock_timestamp()))
                GROUP BY c.id,c.status ORDER BY c.id
                """, db, tx);
            command.Parameters.AddWithValue("agency", agencyId);
            command.Parameters.AddWithValue("actor", actorId);
            var cases = new List<AuditExportCase>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                cases.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3)));
            return cases;
        }, ct);

    public Task<AuditExportList> ListAsync(
        string agencyId, string actorId, string caseId, CancellationToken ct) =>
        InTransactionAsync(agencyId, async (db, tx) =>
        {
            await AuthorizeAsync(db, tx, actorId, caseId, ct);

            var receipts = new List<Receipt>();
            await using (var command = new NpgsqlCommand(
                $"SELECT {ReceiptColumns} FROM audit_export_receipt " +
                "WHERE agency_id=@agency AND case_id=@case ORDER BY created_at DESC,id", db, tx))
            {
                command.Parameters.AddWithValue("agency", agencyId);
                command.Parameters.AddWithValue("case", caseId);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) receipts.Add(Read(reader));
            }

            var uses = new List<(string ExportId, AuditExportUse Use)>();
            await using (var command = new NpgsqlCommand($"""
                SELECT target_id,action,actor_id,"at" FROM audit_event
                WHERE agency_id=@agency AND target_kind='audit_export' AND target_id=ANY(@ids)
                  AND action IN ({Uses}) ORDER BY sequence
                """, db, tx))
            {
                command.Parameters.AddWithValue("agency", agencyId);
                command.Parameters.AddWithValue("ids", receipts.Select(x => x.Id).ToArray());
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    uses.Add((reader.GetString(0), new(reader.GetString(1), reader.GetString(2),
                        reader.GetFieldValue<DateTimeOffset>(3))));
            }

            await AuditAsync(db, tx, agencyId, actorId, "audit_export_list_read",
                "case", caseId, Hash(new { caseId, receipts.Count }), ct);

            return new AuditExportList(caseId, [.. receipts.Select(r =>
            {
                AuditExportUse[] own = [.. uses.Where(x => x.ExportId == r.Id).Select(x => x.Use)];
                return new AuditExportItem(r.Id, r.Purpose, r.Recipient, r.PreparedBy, r.CreatedAt,
                    r.RecordCount, r.RetainUntil, r.LegalHold, own.Length > 0,
                    r.RecordsBytes is not null, own);
            })]);
        }, ct);

    public Task<OpenedAuditExport> OpenAsync(
        string agencyId, string actorId, string caseId, string exportId, CancellationToken ct) =>
        ReleaseAsync(agencyId, actorId, caseId, exportId, "audit_export_opened",
            (manifest, data, _) => new OpenedAuditExport(manifest,
                [.. Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => JsonSerializer.Deserialize<JsonElement>(line))]), ct);

    /// The file name holds no case or child identifier.
    public Task<AuditExportDownload> DownloadAsync(
        string agencyId, string actorId, string caseId, string exportId, string file, CancellationToken ct)
    {
        if (file is not ("records" or "manifest"))
            throw new ArgumentException("Unknown export file.");

        return ReleaseAsync(agencyId, actorId, caseId, exportId, $"audit_export_{file}_downloaded",
            (_, data, manifestBytes) => file == "records"
                ? new AuditExportDownload($"EISC-export-{exportId[..12]}-records.ndjson", "application/x-ndjson", data)
                : new AuditExportDownload($"EISC-export-{exportId[..12]}-manifest.json", "application/json", manifestBytes), ct);
    }

    private Task<T> ReleaseAsync<T>(
        string agencyId, string actorId, string caseId, string exportId, string action,
        Func<AuditExportManifest, byte[], byte[], T> present, CancellationToken ct) =>
        InTransactionAsync(agencyId, async (db, tx) =>
        {
            await AuthorizeAsync(db, tx, actorId, caseId, ct);

            var receipt = await ReadReceiptAsync(db, tx, agencyId, exportId, ct);
            if (receipt is null || receipt.CaseId != caseId)
                throw new UnauthorizedAccessException("Case export unavailable.");
            if (receipt is not { RecordsBytes: { } recordsBytes, ManifestBytes: { } manifestBytes })
                throw new InvalidOperationException("This earlier export cannot be opened.");

            var data = await FetchAsync(new("exports", receipt.RecordsSha256, recordsBytes), ct);
            var manifestData = await FetchAsync(new("exports", receipt.ManifestSha256, manifestBytes), ct);
            var manifest = AuditExportVerifier.Verify(data, manifestData);
            if (manifest.ExportId != receipt.Id || manifest.CaseId != caseId || manifest.AgencyId != agencyId)
                throw new InvalidDataException("The export belongs to another receipt.");

            var result = present(manifest, data, manifestData);
            await AuditAsync(db, tx, agencyId, actorId, action, "audit_export", receipt.Id,
                Hash(new { receipt.Id, action, receipt.Purpose, receipt.Recipient }), ct);
            return result;
        }, ct);

    private async Task<byte[]> FetchAsync(BlobAddress address, CancellationToken ct)
    {
        try
        {
            return await blobs.FetchVerifiedAsync(address, ct);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException("An export file is missing.", error);
        }
    }

    private async Task<T> InTransactionAsync<T>(
        string agencyId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);

        // Row-level security admits only the agency named for this transaction.
        await using (var scope = new NpgsqlCommand(
            "SELECT set_config('eisc.agency_id',@agency,true)", db, tx))
        {
            scope.Parameters.AddWithValue("agency", agencyId);
            await scope.ExecuteNonQueryAsync(ct);
        }

        var result = await work(db, tx);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task AuthorizeAsync(
        NpgsqlConnection db, NpgsqlTransaction tx, string actorId, string caseId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT eisc_case_export_authorize(@actor,@case)", db, tx);
        command.Parameters.AddWithValue("actor", actorId);
        command.Parameters.AddWithValue("case", caseId);
        try
        {
            await command.ExecuteScalarAsync(ct);
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            throw new UnauthorizedAccessException("Case export denied.");
        }
    }

    private static async Task<Receipt?> ReadReceiptAsync(
        NpgsqlConnection db, NpgsqlTransaction tx, string agencyId, string id, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {ReceiptColumns} FROM audit_export_receipt WHERE agency_id=@agency AND id=@id", db, tx);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    private static Receipt Read(NpgsqlDataReader r)
    {
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        long? Long(int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
        return new(r.GetString(0), r.GetString(1), Text(2), Text(3), r.GetString(4),
            r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetInt32(6),
            r.GetString(7), r.GetString(8), r.GetFieldValue<DateTimeOffset>(9), r.GetBoolean(10),
            Long(11), Long(12), r.GetString(13));
    }

    private static async Task<bool> IsReleasedAsync(
        NpgsqlConnection db, NpgsqlTransaction tx, string agencyId, string id, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT EXISTS (SELECT 1 FROM audit_event WHERE agency_id=@agency
                AND target_kind='audit_export' AND target_id=@id AND action IN ({Uses}))
            """, db, tx);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private static async Task AuditAsync(
        NpgsqlConnection db, NpgsqlTransaction tx, string agencyId, string actorId, string action,
        string targetKind, string targetId, string requestHash, CancellationToken ct)
    {
        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_event
              (agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",
               request_hash,created_by,created_at)
            SELECT @agency,@id,@actor,'audit',@action,@kind,@target,t,@request,@actor,t
            FROM clock_timestamp() t
            """, db, tx);
        audit.Parameters.AddWithValue("agency", agencyId);
        audit.Parameters.AddWithValue("id", Guid.NewGuid().ToString("N"));
        audit.Parameters.AddWithValue("actor", actorId);
        audit.Parameters.AddWithValue("action", action);
        audit.Parameters.AddWithValue("kind", targetKind);
        audit.Parameters.AddWithValue("target", targetId);
        audit.Parameters.AddWithValue("request", requestHash);
        await audit.ExecuteNonQueryAsync(ct);
    }

    private static string Hash<T>(T value) =>
        ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(value));

    private static AuditExportResponse Response(Receipt r, string disposition, bool released) =>
        new(r.Id, r.CaseId, r.Purpose, r.Recipient, r.PreparedBy, r.CreatedAt, r.RecordCount,
            r.RecordsSha256, r.ManifestSha256, r.RetainUntil, r.LegalHold, released, disposition);
}
