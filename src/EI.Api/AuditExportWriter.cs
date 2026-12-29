using System.Text;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Api;

public sealed record AuditExportResponse(
    string RequestId,
    string CaseId,
    string JsonlBlobSha256,
    string ManifestBlobSha256,
    string JsonlSha256,
    string ManifestSha256,
    DateTimeOffset RetainUntil,
    bool LegalHold,
    bool Released,
    string Disposition);

public sealed class AuditExportWriter(string connectionString, WindowsFileBlobStore blobs)
{
    public async Task<AuditExportResponse> WriteAsync(
        string agencyId,
        string actorId,
        string caseId,
        string idempotencyKey,
        DateTimeOffset now,
        CancellationToken ct)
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

        var requestHash = EI.Shared.ContentHash.Sha256(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { agencyId, actorId, caseId, idempotencyKey }));
        await using (var existing = new NpgsqlCommand("""
            SELECT id, jsonl_blob_sha256, manifest_blob_sha256, jsonl_sha256,
                   manifest_sha256, retain_until, legal_hold, released, request_hash
            FROM audit_export_receipt
            WHERE agency_id=@agency AND idempotency_key=@key
            """, db, tx))
        {
            existing.Parameters.AddWithValue("agency", agencyId);
            existing.Parameters.AddWithValue("key", idempotencyKey);
            await using var reader = await existing.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                if (reader.GetString(8) != requestHash)
                    throw new InvalidOperationException("Conflicting audit export request.");
                return ReadResponse(reader, caseId, "audit_export_replay");
            }
        }

        var entries = new List<AuditExportEntry>();
        await using (var command = new NpgsqlCommand("""
            SELECT sequence, id, actor_id, purpose, action, target_kind,
                   target_id, at, request_hash, prev_hash, entry_hash
            FROM audit_event
            WHERE agency_id=@agency AND (
                target_kind='case' AND target_id=@case
                OR target_kind='revenue_line' AND target_id IN (
                    SELECT id FROM revenue_line WHERE agency_id=@agency AND case_id=@case))
            ORDER BY sequence
            """, db, tx))
        {
            command.Parameters.AddWithValue("agency", agencyId);
            command.Parameters.AddWithValue("case", caseId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                entries.Add(new AuditExportEntry(
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7),
                    reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.GetString(10)));
            }
        }

        var packet = AuditExportPacketBuilder.Build(agencyId, caseId, entries, now);
        AuditExportVerifier.Verify(packet);
        var jsonl = await blobs.PutAsync("exports", Encoding.UTF8.GetBytes(packet.Jsonl), "application/x-ndjson", ct);
        var manifest = await blobs.PutAsync("exports", packet.ManifestBytes, "application/json", ct);
        var id = EI.Shared.ContentHash.Sha256(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { Contract = "eisc.audit-export-receipt.v1", agencyId, idempotencyKey }));

        await using var insert = new NpgsqlCommand("""
            INSERT INTO audit_export_receipt
              (agency_id,id,actor_id,case_id,idempotency_key,request_hash,
               jsonl_sha256,manifest_sha256,jsonl_blob_sha256,manifest_blob_sha256,
               retain_until,legal_hold,released,release_blocked,created_by,created_at)
            VALUES (@agency,@id,@actor,@case,@key,@request,@jsonl,@manifest,
                    @jsonlblob,@manifestblob,@retain,@hold,false,false,@actor,@created)
            """, db);
        insert.Transaction = tx;
        insert.Parameters.AddWithValue("agency", agencyId);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("actor", actorId);
        insert.Parameters.AddWithValue("case", caseId);
        insert.Parameters.AddWithValue("key", idempotencyKey);
        insert.Parameters.AddWithValue("request", requestHash);
        insert.Parameters.AddWithValue("jsonl", packet.Manifest.JsonlSha256);
        insert.Parameters.AddWithValue("manifest", packet.Manifest.ManifestSha256);
        insert.Parameters.AddWithValue("jsonlblob", jsonl.Sha256);
        insert.Parameters.AddWithValue("manifestblob", manifest.Sha256);
        insert.Parameters.AddWithValue("retain", packet.Manifest.RetainUntil);
        insert.Parameters.AddWithValue("hold", packet.Manifest.LegalHold);
        insert.Parameters.AddWithValue("created", now);
        await insert.ExecuteNonQueryAsync(ct);

        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_event
              (agency_id,id,actor_id,purpose,action,target_kind,target_id,at,
               request_hash,created_by,created_at)
            VALUES (@agency,@id,@actor,'audit','audit_export_built','case',@case,
                    @at,@request,@actor,@at)
            """, db);
        audit.Transaction = tx;
        audit.Parameters.AddWithValue("agency", agencyId);
        audit.Parameters.AddWithValue("id", Guid.NewGuid().ToString("N"));
        audit.Parameters.AddWithValue("actor", actorId);
        audit.Parameters.AddWithValue("case", caseId);
        audit.Parameters.AddWithValue("at", now);
        audit.Parameters.AddWithValue("request", requestHash);
        await audit.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        return new AuditExportResponse(id, caseId, jsonl.Sha256, manifest.Sha256,
            packet.Manifest.JsonlSha256, packet.Manifest.ManifestSha256,
            packet.Manifest.RetainUntil, packet.Manifest.LegalHold, false, "audit_export_built");
    }

    private static AuditExportResponse ReadResponse(NpgsqlDataReader r, string caseId, string disposition) =>
        new(r.GetString(0), caseId, r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), r.GetBoolean(6),
            r.GetBoolean(7), disposition);
}
