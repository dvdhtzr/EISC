using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string ExportReviewer = "M18-REVIEWER";

    private static async Task PrepareExportReviewerAsync(NpgsqlConnection admin, string actor, string? caseId)
    {
        await Execute(admin, $"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES('AGY-A','{actor}-PERSON','staff',true,'Synthetic export reviewer','TEST',clock_timestamp())
            ON CONFLICT DO NOTHING;
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES('AGY-A','{actor}','{actor}-PERSON',lower('{actor}'),ARRAY['supervisor'],'synthetic','synthetic','TEST',clock_timestamp())
            ON CONFLICT DO NOTHING;
            """);
        if (caseId is not null)
            await Execute(admin, $"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','{actor}-{caseId}','{caseId}','{actor}','supervisor','audit_export',
                    clock_timestamp(),'{actor}','TEST',clock_timestamp())
                ON CONFLICT DO NOTHING;
                """);
    }

    private static string[] SectionIds(IEnumerable<JsonElement> records, string section) =>
        [.. records.Where(x => x.GetProperty("section").GetString() == section)
            .Select(x => x.GetProperty("id").GetString()!)];

    // The export the API performs: the restricted runtime login, the real
    // receipt and row-level security.
    private static async Task VerifyM7ExportWriterAsync(NpgsqlConnection admin, string password)
    {
        var root = Path.Combine(Path.GetTempPath(), "eisc-m7-writer-" + Guid.NewGuid().ToString("N"));
        try
        {
            await PrepareExportReviewerAsync(admin, ExportReviewer, CaseId);
            await PrepareExportReviewerAsync(admin, "M18-UNASSIGNED", null);
            await VerifyExportCoversEveryTableAsync(admin);
            await AddStaffingEntriesAsync(admin);

            var store = new WindowsFileBlobStore(root);
            // One document of the case is stored. The others are missing.
            var plan = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "seed", "plan.txt"));
            var planAddress = await store.PutAsync("originals", plan, "text/plain");
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), store);
            Task<AuditExportResponse> Export(string key, string agency = Agency, string actor = ExportReviewer,
                string caseId = CaseId, string purpose = "payer_audit", string recipient = "Synthetic payer") =>
                exports.WriteAsync(new(agency, actor, caseId, key, purpose, recipient), CancellationToken.None);

            var written = await Export("M7-WRITER");
            var replay = await Export("M7-WRITER");
            Check(written.Disposition == "audit_export_built" &&
                  replay == written with { Disposition = "audit_export_replay" } &&
                  written is { Purpose: "payer_audit", Recipient: "Synthetic payer", Released: false } &&
                  await Count(admin, "SELECT count(*) FROM audit_export_receipt") == 1 &&
                  await Count(admin, "SELECT count(*) FROM audit_event WHERE action='audit_export_built' AND target_id='DEMO-001'") == 1 &&
                  await True(admin, "SELECT eisc_verify_audit_chain()"),
                "M7 audit export was not recorded exactly once.");

            // A repeated request must name the same purpose and recipient, and a case this reviewer may export.
            await Reject<UnauthorizedAccessException>(() => Export("M7-WRITER", caseId: "OTHER-CASE"));
            await Reject<InvalidOperationException>(() => Export("M7-WRITER", purpose: "legal_request"));
            await Reject<InvalidOperationException>(() => Export("M7-WRITER", recipient: "Somebody else"));
            await Reject<ArgumentException>(() => Export("M7-PURPOSE", purpose: "curiosity"));
            await Reject<ArgumentException>(() => Export("M7-RECIPIENT", recipient: " "));
            // The database refuses anyone without a current export assignment.
            await Reject<UnauthorizedAccessException>(() => Export("M7-UNASSIGNED", actor: "M18-UNASSIGNED"));
            await Reject<UnauthorizedAccessException>(() => Export("M7-OTHER-CASE", caseId: "OTHER-CASE"));
            await Reject<UnauthorizedAccessException>(() => Export("M7-OTHER-AGENCY", agency: "AGY-B"));
            await Reject<PostgresException>(() => Execute(admin, """
                INSERT INTO audit_export_receipt SELECT (jsonb_populate_record(r,
                    '{"id":"0000000000000000000000000000000000000000000000000000000000000000","idempotency_key":"M7-NO-PURPOSE","purpose":null}')).*
                FROM audit_export_receipt r
                """));
            Check(await Count(admin, "SELECT count(*) FROM audit_export_receipt") == 1 &&
                  await True(admin, "SELECT NOT has_table_privilege('eisc_runtime','audit_export_receipt','UPDATE') " +
                      "AND NOT has_table_privilege('eisc_runtime','audit_export_receipt','DELETE') " +
                      "AND NOT has_function_privilege('eisc_packet_operator','eisc_case_export_records(text,text)','EXECUTE')"),
                "M7 rejected export left a receipt.");
            Console.WriteLine("M7_EXPORT_RUNTIME_WRITER_PASS");

            // Opening and downloading are checked and recorded each time.
            var opened = await exports.OpenAsync(Agency, ExportReviewer, CaseId, written.ExportId, CancellationToken.None);
            var records = opened.Records;
            string[] Expected(string sql)
            {
                using var command = new NpgsqlCommand(sql, admin);
                using var reader = command.ExecuteReader();
                var ids = new List<string>();
                while (reader.Read()) ids.Add(reader.GetString(0));
                ids.Sort(StringComparer.Ordinal);
                return [.. ids];
            }
            foreach (var (section, table) in new[] { ("contact", "event"), ("task", "task"),
                ("staffing_action", "staffing_action"), ("staffing_preference", "staffing_preference"),
                ("staffing_outreach", "staffing_outreach"), ("staffing_timing", "staffing_timing_report"),
                ("staffing_delivery", "staffing_delivery_report"), ("staffing_review", "staffing_report_review"),
                ("service", "service"), ("plan", "plan"),
                ("assignment", "assignment") })
                Check(SectionIds(records, section).SequenceEqual(
                    Expected($"SELECT id FROM {table} WHERE case_id='DEMO-001'")),
                    $"The export does not hold every {section} of the case.");
            foreach (var section in new[] { "staffing_action", "staffing_preference", "staffing_outreach",
                "staffing_timing", "staffing_delivery", "staffing_review" })
                Check(SectionIds(records, section).Length > 0 &&
                      !SectionIds(records, section).Any(x => x.StartsWith("bbbb", StringComparison.Ordinal)),
                    $"{section} is missing or holds another case.");
            Check(SectionIds(records, "contact").Length > 5 && SectionIds(records, "task").Length > 1 &&
                  SectionIds(records, "account").Contains(ExportReviewer) &&
                  SectionIds(records, "document").Length > 0 &&
                  opened.Manifest.RecordCount == records.Count &&
                  opened.Manifest is { Purpose: "payer_audit", Recipient: "Synthetic payer", PreparedBy: ExportReviewer },
                "The export or its manifest is incomplete.");
            var text = string.Join('\n', records.Select(x => x.GetRawText()));
            Check(!text.Contains("argon2", StringComparison.Ordinal) && !text.Contains("totp", StringComparison.Ordinal) &&
                  !text.Contains("login_name", StringComparison.Ordinal),
                "The export holds sign-in material.");
            var missing = opened.Manifest.Gaps.Single(x => x.Code == "original_documents_not_enclosed").Items;
            Check(opened.Manifest.Files.Select(x => x.Name).SequenceEqual(
                      ["index.pdf", "records.ndjson", "originals/001-BLOB-PLAN.txt"]) &&
                  missing.Order().SequenceEqual(SectionIds(records, "document").Where(x => x != "BLOB-PLAN").Order()) &&
                  missing.Contains("BLOB-CONSENT"),
                "The export does not say which documents it encloses.");
            Console.WriteLine("M18_EXPORT_COMPLETE_PASS");

            foreach (var name in new[] { "records", "manifest" })
            {
                var file = await exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, name, CancellationToken.None);
                Check(EI.Shared.ContentHash.Sha256(file.Bytes) ==
                        (name == "records" ? written.RecordsSha256 : written.ManifestFileSha256) &&
                      !file.Name.Contains(CaseId, StringComparison.Ordinal),
                    "A downloaded file differs from the recorded export.");
            }
            var index = await exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, "index", CancellationToken.None);
            Check(index.Bytes.AsSpan().StartsWith("%PDF-"u8) && index.ContentType == "application/pdf",
                "The index is not a PDF.");
            var whole = await exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, "packet", CancellationToken.None);
            using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(whole.Bytes)))
            {
                byte[] Entry(string name)
                {
                    using var source = zip.GetEntry(name)!.Open();
                    using var copy = new MemoryStream();
                    source.CopyTo(copy);
                    return copy.ToArray();
                }
                Check(zip.Entries.Count == 4 && Entry("originals/001-BLOB-PLAN.txt").SequenceEqual(plan) &&
                      Entry("index.pdf").SequenceEqual(index.Bytes), "The packet does not hold its files.");
                AuditExportVerifier.Verify(opened.Manifest.Files.ToDictionary(x => x.Name, x => Entry(x.Name)),
                    Entry("manifest.json"));
            }
            var history = await exports.ListAsync(Agency, ExportReviewer, CaseId, CancellationToken.None);
            Check(history.Exports.Single() is { Released: true } item &&
                  item.Releases.Select(x => x.Action).SequenceEqual(
                      ["audit_export_opened", "audit_export_records_downloaded", "audit_export_manifest_downloaded",
                       "audit_export_index_downloaded", "audit_export_packet_downloaded"]) &&
                  item.Releases.All(x => x.ActorId == ExportReviewer) &&
                  await True(admin, "SELECT eisc_verify_audit_chain()"),
                "Opening and downloading the export were not recorded.");
            foreach (var actor in new[] { "M18-UNASSIGNED", "OSC-001" })
            {
                await Reject<UnauthorizedAccessException>(() => exports.ListAsync(Agency, actor, CaseId, CancellationToken.None));
                await Reject<UnauthorizedAccessException>(() => exports.OpenAsync(Agency, actor, CaseId, written.ExportId, CancellationToken.None));
                await Reject<UnauthorizedAccessException>(() => exports.DownloadAsync(Agency, actor, CaseId, written.ExportId, "records", CancellationToken.None));
            }
            await Reject<UnauthorizedAccessException>(() => exports.OpenAsync(Agency, ExportReviewer, CaseId, new string('0', 64), CancellationToken.None));

            // An ended assignment closes the export at once.
            await Execute(admin, $"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='{ExportReviewer}-DEMO-001'");
            await Reject<UnauthorizedAccessException>(() => exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, "records", CancellationToken.None));
            await Execute(admin, $"UPDATE assignment SET \"end\"=NULL WHERE id='{ExportReviewer}-DEMO-001'");

            // An export from before the PDF still opens, but has no PDF.
            var (_, earlier) = AuditExportPacketBuilder.Seal(opened.Manifest with
            {
                Contract = "eisc.audit-export.v2", ExportId = new string('e', 64),
                Files = [.. opened.Manifest.Files.Where(x => x.Name == "records.ndjson")]
            });
            var earlierAddress = await store.PutAsync("exports", earlier, "application/json");
            await Execute(admin, $$"""
                ALTER TABLE audit_export_receipt DROP CONSTRAINT audit_export_files_check;
                INSERT INTO audit_export_receipt SELECT (jsonb_populate_record(r, jsonb_build_object(
                    'id',repeat('e',64),'idempotency_key','M18-EARLIER','packet_files',NULL,
                    'manifest_blob_sha256','{{earlierAddress.Sha256}}','manifest_bytes',{{earlierAddress.LengthBytes}}))).*
                FROM audit_export_receipt r;
                ALTER TABLE audit_export_receipt ADD CONSTRAINT audit_export_files_check CHECK (
                    packet_files IS NOT NULL AND jsonb_typeof(packet_files)='array' AND packet_files<>'[]'::jsonb) NOT VALID;
                """);
            Check((await exports.OpenAsync(Agency, ExportReviewer, CaseId, new string('e', 64), CancellationToken.None))
                    .Records.Count == records.Count &&
                  (await exports.ListAsync(Agency, ExportReviewer, CaseId, CancellationToken.None)).Exports
                    .Single(x => x.ExportId == new string('e', 64)) is { Available: true, HasIndex: false },
                "An earlier export no longer opens.");
            await Reject<InvalidOperationException>(() => exports.DownloadAsync(Agency, ExportReviewer, CaseId, new string('e', 64), "index", CancellationToken.None));

            // A file changed on disk is never handed out.
            var planPath = Path.Combine(root, "originals", planAddress.Sha256);
            await File.AppendAllTextAsync(planPath, "tampered");
            await Reject<InvalidDataException>(() => exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, "packet", CancellationToken.None));
            await File.WriteAllBytesAsync(planPath, plan);
            await exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, "packet", CancellationToken.None);
            var path = Path.Combine(root, "exports", written.RecordsSha256);
            await File.AppendAllTextAsync(path, "tampered");
            await Reject<InvalidDataException>(() => exports.DownloadAsync(Agency, ExportReviewer, CaseId, written.ExportId, "records", CancellationToken.None));
            File.Delete(path);
            await Reject<InvalidDataException>(() => exports.OpenAsync(Agency, ExportReviewer, CaseId, written.ExportId, CancellationToken.None));
            Console.WriteLine("M18_EXPORT_RELEASE_PASS");
        }
        finally
        {
            await Execute(admin, RemoveStaffingEntries);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    // A new table must be exported, or listed with the reason why it is not.
    private static async Task VerifyExportCoversEveryTableAsync(NpgsqlConnection admin)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand("""
            SELECT tablename::text FROM pg_tables
            WHERE schemaname='public' AND tablename<>'__EFMigrationsHistory'
            """, admin))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        var known = CaseExportSections.Included.Values.Concat(CaseExportSections.Excluded.Keys)
            .Concat(CaseExportSections.NotCaseRecords).ToArray();
        Check(known.Distinct().Count() == known.Length && tables.SetEquals(known),
            "Tables neither exported nor explained: " + string.Join(", ",
                tables.Except(known).Concat(known.Except(tables))));
        Console.WriteLine("M18_EXPORT_COVERAGE_PASS");
    }

    // One invented entry of every staffing kind, for the exported case and for
    // another one. The export only reads them, so the linked rows are not needed.
    private const string RemoveStaffingEntries = """
        SET session_replication_role=replica;
        DELETE FROM staffing_action WHERE request_hash=repeat('18',32);
        DELETE FROM staffing_preference WHERE request_hash=repeat('18',32);
        DELETE FROM staffing_outreach WHERE request_hash=repeat('18',32);
        DELETE FROM staffing_timing_report WHERE request_hash=repeat('18',32);
        DELETE FROM staffing_delivery_report WHERE request_hash=repeat('18',32);
        DELETE FROM staffing_report_review WHERE request_hash=repeat('18',32);
        SET session_replication_role=origin;
        """;

    private static async Task AddStaffingEntriesAsync(NpgsqlConnection admin)
    {
        foreach (var (letter, caseId) in new[] { ("a", CaseId), ("b", "OTHER-CASE") })
        {
            var row = $"'AGY-A',repeat('{letter}',64),'{caseId}','M18-SERVICE-{letter}',1";
            var end = $"'M18-EVENT-{letter}',repeat('18',32),'{{}}',now()";
            await Execute(admin, $"""
                SET session_replication_role=replica;
                INSERT INTO staffing_action(agency_id,id,case_id,service_id,revision,operation,state,actor_id,created_by,
                    evidence_event_id,request_hash,result_json,created_at)
                VALUES ({row},'open_search','searching','M18','M18',{end});
                INSERT INTO staffing_preference(agency_id,id,case_id,service_id,version,
                    evidence_event_id,request_hash,result_json,created_at) VALUES ({row},{end});
                INSERT INTO staffing_outreach(agency_id,id,case_id,service_id,version,recipient_id,
                    evidence_event_id,request_hash,result_json,created_at) VALUES ({row},'M18-PROVIDER',{end});
                INSERT INTO staffing_timing_report(agency_id,id,case_id,service_id,version,
                    evidence_event_id,request_hash,result_json,created_at) VALUES ({row},{end});
                INSERT INTO staffing_delivery_report(agency_id,id,case_id,service_id,version,operation,
                    evidence_event_id,request_hash,result_json,created_at) VALUES ({row},'interruption',{end});
                INSERT INTO staffing_report_review(agency_id,id,case_id,service_id,version,target_event_id,kind,
                    target_hash,blob_id,source_hash,reviewer_id,decision,finding,request_hash,created_at)
                VALUES ('AGY-A',repeat('{letter}',32),'{caseId}','M18-SERVICE-{letter}',1,'M18-EVENT-{letter}','delivery',
                    repeat('0',64),'M18-BLOB',repeat('0',64),'M18','verified','Synthetic finding',repeat('18',32),now());
                SET session_replication_role=origin;
                """);
        }
    }

    // The same through the web workspace, in the prepared demo. OSC-001 may
    // export both demo cases.
    private static async Task VerifyM18BrowserExportAsync(NpgsqlConnection admin, SliceSend send)
    {
        const string exports = $"{SliceCase}/exports";
        var id = Guid.NewGuid().ToString("N");
        object Body(string purpose = "internal_review", string recipient = "Synthetic compliance lead",
            string? key = null) => new { id = key ?? id, purpose, recipient };

        var cases = (await SliceReadAsync(send, "/api/workspace/exports/cases")).GetProperty("cases")
            .EnumerateArray().Select(x => x.GetProperty("caseId").GetString()).ToArray();
        Check(cases.SequenceEqual([CaseId, SupervisedCase]), "The export case list is wrong.");

        foreach (var (body, status) in new[]
        {
            (Body(purpose: "curiosity"), HttpStatusCode.BadRequest),
            (Body(recipient: ""), HttpStatusCode.BadRequest),
            (Body(key: "not-an-id"), HttpStatusCode.BadRequest)
        })
            Check((await send(HttpMethod.Post, exports, body)).Status == status, "An invalid export was accepted.");

        var built = await send(HttpMethod.Post, exports, Body());
        var again = await send(HttpMethod.Post, exports, Body());
        var export = built.Body.GetProperty("exportId").GetString();
        Check(built.Status == HttpStatusCode.OK && again.Status == HttpStatusCode.OK &&
              again.Body.GetProperty("exportId").GetString() == export,
            "The browser export failed or was repeated.");
        CheckRefused(await send(HttpMethod.Post, exports, Body(recipient: "Somebody else")),
            "export_request_conflict", "A changed retry was accepted.");

        var packet = await SliceReadAsync(send, $"{exports}/{export}");
        var records = packet.GetProperty("records").EnumerateArray().ToArray();
        Check(packet.GetProperty("manifest").GetProperty("purpose").GetString() == "internal_review" &&
              SectionIds(records, "billing_line").Length > 0 && SectionIds(records, "contact").Length > 5 &&
              !packet.GetRawText().Contains(SupervisedCase, StringComparison.Ordinal),
            "The browser packet is incomplete or holds another case.");
        Check(packet.GetProperty("manifest").GetProperty("files")[0].GetProperty("name").GetString() == "index.pdf",
            "The browser packet has no PDF.");
        foreach (var file in new[] { "manifest", "unknown" })
            Check((await send(HttpMethod.Get, $"{exports}/{export}/files/{file}")).Status ==
                (file == "unknown" ? HttpStatusCode.NotFound : HttpStatusCode.OK), "The download answer is wrong.");
        Check((await send(HttpMethod.Get, $"/api/workspace/cases/{SupervisedCase}/exports/{export}")).Status
            == HttpStatusCode.Forbidden, "An export opened through another case.");
        Check((await SliceReadAsync(send, exports)).GetProperty("exports").EnumerateArray()
            .Single(x => x.GetProperty("exportId").GetString() == export)
            .GetProperty("releases").GetArrayLength() == 2 &&
            await True(admin, "SELECT eisc_verify_audit_chain()"), "The release history is wrong.");
        Console.WriteLine("M18_EXPORT_BROWSER_PASS");
    }
}
