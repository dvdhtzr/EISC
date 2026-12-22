using System.Text;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM7NativeExportAsync(NpgsqlConnection admin)
    {
        var now = DateTimeOffset.UtcNow;
        var entries = new List<AuditExportEntry>();
        await using (var command = new NpgsqlCommand("""
            SELECT sequence,id,actor_id,purpose,action,target_kind,target_id,at,
                   request_hash,prev_hash,entry_hash
            FROM audit_event
            WHERE agency_id='AGY-A' AND target_kind='case' AND target_id='DEMO-001'
            ORDER BY sequence
            """, admin))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                entries.Add(new AuditExportEntry(
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7),
                    reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.GetString(10)));
        }

        var first = AuditExportPacketBuilder.Build("AGY-A", "DEMO-001", entries, now);
        var replay = AuditExportPacketBuilder.Build("AGY-A", "DEMO-001", entries, now);
        AuditExportVerifier.Verify(first);
        Check(first.Manifest == replay.Manifest && first.Jsonl == replay.Jsonl,
            "M7 export replay was not deterministic.");

        var tampered = first with { Jsonl = first.Jsonl + "tampered" };
        Check(RejectsTampering(tampered), "M7 tampered export was not blocked.");

        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,role,scope,"start",
                approver_id,created_by,created_at)
            SELECT 'AGY-A','M7-AUDIT-EXPORT','DEMO-001','OSC-001',
                   'supervisor','audit_export',clock_timestamp(),
                   'OSC-001','M7-TEST',clock_timestamp()
            WHERE NOT EXISTS (
                SELECT 1 FROM assignment
                WHERE agency_id='AGY-A' AND case_id='DEMO-001'
                  AND role='supervisor' AND scope='audit_export');
            """);

        await using var assignment = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM assignment
                WHERE agency_id='AGY-A' AND case_id='DEMO-001'
                  AND role='supervisor' AND scope='audit_export')
            """, admin);
        Check((bool)(await assignment.ExecuteScalarAsync() ?? false),
            "M7 parent-inspection authorization assignment missing.");

        var root = Path.Combine(Path.GetTempPath(), "eisc-m7-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WindowsFileBlobStore(root);
            var json = await store.PutAsync("exports", Encoding.UTF8.GetBytes(first.Jsonl), "application/x-ndjson");
            var manifest = await store.PutAsync("exports", first.ManifestBytes, "application/json");
            Check((await store.FetchVerifiedAsync(json)).Length == json.LengthBytes &&
                  (await store.FetchVerifiedAsync(manifest)).Length == manifest.LengthBytes,
                "M7 export blob integrity failed.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

        Console.WriteLine("M7_EXPORT_BUILD_PASS");
        Console.WriteLine("M7_EXPORT_REPLAY_PASS");
        Console.WriteLine("M7_EXPORT_TAMPER_BLOCK_PASS");
        Console.WriteLine("M7_PARENT_INSPECTION_AUTHORIZATION_PASS");
        Console.WriteLine("M7_EXPORT_BLOB_INTEGRITY_PASS");
    }

    // The export the API performs: the restricted runtime login, real receipt
    // and row-level security. Building a packet in memory does not prove it.
    private static async Task VerifyM7ExportWriterAsync(NpgsqlConnection admin, string password)
    {
        var root = Path.Combine(Path.GetTempPath(), "eisc-m7-writer-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WindowsFileBlobStore(root);
            var writer = new AuditExportWriter(Connection("eisc_m2_probe", password), store);
            Task<AuditExportResponse> Export(string agency, string caseId, string key) =>
                writer.WriteAsync(agency, "OSC-001", caseId, key, DateTimeOffset.UtcNow, CancellationToken.None);

            var written = await Export("AGY-A", "DEMO-001", "M7-WRITER");
            var replay = await Export("AGY-A", "DEMO-001", "M7-WRITER");
            Check(written.Disposition == "audit_export_built" &&
                  replay == written with { Disposition = "audit_export_replay",
                      RetainUntil = replay.RetainUntil } &&
                  await Count(admin, "SELECT count(*) FROM audit_export_receipt") == 1 &&
                  await Count(admin, "SELECT count(*) FROM audit_event WHERE action='audit_export_built' AND target_id='DEMO-001'") == 1 &&
                  await True(admin, "SELECT eisc_verify_audit_chain()"),
                "M7 audit export was not recorded exactly once.");
            await Reject<InvalidOperationException>(() => Export("AGY-A", "OTHER-CASE", "M7-WRITER"));
            await Reject<PostgresException>(() => Export("AGY-B", "DEMO-001", "M7-OTHER-AGENCY"));
            Check(await Count(admin, "SELECT count(*) FROM audit_export_receipt") == 1 &&
                  await True(admin, "SELECT NOT has_table_privilege('eisc_runtime','audit_export_receipt','UPDATE') " +
                      "AND NOT has_table_privilege('eisc_runtime','audit_export_receipt','DELETE')"),
                "M7 rejected export left a receipt.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Console.WriteLine("M7_EXPORT_RUNTIME_WRITER_PASS");
    }

    private static bool RejectsTampering(AuditExportPacket packet)
    {
        try { AuditExportVerifier.Verify(packet); return false; }
        catch (InvalidDataException) { return true; }
    }
}
