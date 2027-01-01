using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Address, caregivers and language keep their history. EI-11: a new address
    // leaves the signed plan as it is and says that they differ.
    private static async Task VerifyM20FamilyRecordAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M20-FAM-COORD", other = "M20-FAM-OTHER", reviewer = "M20-FAM-REVIEW", caseId = "M20-FAM-CASE", child = "M20-FAM-CHILD";
        var root = $"/api/workspace/cases/{caseId}";
        string family = root + "/family", records = family + "/records";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m20-family-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Kai Synthetic','2024-06-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}',
                        'ei_number','M20-FAM-100','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','M20-FAM-PLAN','case_id','{{caseId}}'))).*
                        FROM plan p WHERE p.id='IFSP-001' AND p.version=1;
                    INSERT INTO service SELECT (jsonb_populate_record(s,jsonb_build_object('id','M20-FAM-'||s.id,'case_id','{{caseId}}',
                        'plan_id','M20-FAM-PLAN','authorization_id',NULL,'authorization_version',NULL,
                        'first_visit_on',NULL,'first_visit_evidence_event_id',NULL))).* FROM service s
                        WHERE s.id IN ('SVC-SPCH-001','SVC-SI-001','SVC-SC-001');
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Read(string actor = coordinator) => host.ExpectAsync(HttpStatusCode.OK, actor, family, null, "The family record is unreadable");
            object Address(string street, string? unit = null) => new { street, unit, city = "Brooklyn", state = "NY", postalCode = "11201" };
            object Body(string id, string kind, object? details, string from, string change = "new", string? subject = null, string? expects = null,
                string source = "Mother, by phone") => new { id, kind, subject, change, expects, validFrom = from, source, details };
            async Task<string> Save(string kind, object? details, string from, string change = "new", string? subject = null, string? expects = null)
            {
                var id = NewId();
                for (var attempt = 0; attempt < 2; attempt++)
                    await host.ExpectAsync(HttpStatusCode.OK, coordinator, records, Body(id, kind, details, from, change, subject, expects), "Not saved");
                return id;
            }
            async Task<JsonElement[]> Entries(string kind) => [.. (await Read()).GetProperty("records").EnumerateArray()
                .Where(x => x.GetProperty("kind").GetString() == kind)];
            async Task<JsonElement> Current(string kind) => (await Entries(kind)).Single(x => x.GetProperty("current").GetBoolean());
            async Task<string?> Flag() => (await Read()).GetProperty("planAddress") is { ValueKind: JsonValueKind.Object } flag
                ? flag.GetProperty("status").GetString() : null;
            async Task<string> Plan()
            {
                await using var command = new NpgsqlCommand($"""
                    SELECT md5((SELECT jsonb_agg(to_jsonb(p) ORDER BY p.id,p.version) FROM plan p WHERE p.case_id='{caseId}')::text
                        ||(SELECT jsonb_agg(to_jsonb(s) ORDER BY s.id) FROM service s WHERE s.case_id='{caseId}')::text)
                    """, admin);
                return (string)(await command.ExecuteScalarAsync())!;
            }
            var plan = await Plan();

            // Only the coordinator of the case writes. The entries must make sense.
            await host.ExpectAsync(HttpStatusCode.Forbidden, other, records, Body(NewId(), "address", Address("1 Test Street"), "2026-01-01"), "A stranger saved");
            await host.ExpectAsync(HttpStatusCode.Forbidden, reviewer, records, Body(NewId(), "address", Address("1 Test Street"), "2026-01-01"), "A supervisor saved");
            foreach (var bad in new[]
                {
                    Body(NewId(), "address", Address(" "), "2026-01-01"), Body(NewId(), "address", Address("1 Test Street"), "2999-01-01"),
                    Body(NewId(), "address", new { street = "1 Test Street", city = "Brooklyn", state = "New York", postalCode = "11201" }, "2026-01-01"),
                    Body(NewId(), "address", new { street = "1 Test Street", city = "Brooklyn", state = "NY", postalCode = "11201", extra = "x" }, "2026-01-01"),
                    Body(NewId(), "address", Address("1 Test Street"), "2026-01-01", "end"), Body(NewId(), "address", null, "2026-01-01"),
                    Body(NewId(), "income", Address("1 Test Street"), "2026-01-01"), Body(NewId(), "address", Address("1 Test Street"), "2026-01-01", source: ""),
                    Body(NewId(), "language", new { language = "" }, "2026-01-01"),
                    Body(NewId(), "caregiver", new { name = "Avery Synthetic", relationship = "boss", interpreter = "unknown" }, "2026-01-01")
                })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, records, bad, "An invalid entry was accepted");

            // The address at the signing, then a move. The plan stays, and both screens say that they differ.
            Check(await Flag() is null, "A missing address was compared with the plan.");
            var first = await Save("address", Address("1 Test Street"), "2026-01-01");
            Check(await Flag() == "same", "An unchanged address is flagged.");
            await host.ConflictAsync("family_changed", coordinator, records, Body(NewId(), "address", Address("2 Test Street"), "2026-11-02"));
            await host.ConflictAsync("family_date_order", coordinator, records,
                Body(NewId(), "address", Address("2 Test Street"), "2025-12-31", expects: first));
            var moved = await Save("address", Address("2 Test Street", "4B"), "2026-11-02", expects: first);
            await host.ConflictAsync("family_save_reused", coordinator, records, Body(moved, "address", Address("3 Test Street"), "2026-11-02", expects: first));
            Check(await Flag() == "different" && await Plan() == plan, "EI-11: the plan changed or the difference is not flagged.");
            var details = (await Read()).GetProperty("planAddress");
            Check(details.GetProperty("signedOn").GetString() == "2026-10-12" && details.GetProperty("homeServices").GetInt32() == 2 &&
                details.GetProperty("address").GetProperty("street").GetString() == "1 Test Street", $"Unexpected difference: {details}");
            var workspace = await host.ExpectAsync(HttpStatusCode.OK, coordinator, root + "/coordinator?asOf=2099-01-01T00:00:00Z&businessDate=2026-11-02",
                null, "The case page is unreadable");
            Check(workspace.GetProperty("planAddress").GetString() == "different", "The case page does not flag the new address.");
            Check((await Read(reviewer)).GetProperty("planAddress").ValueKind == JsonValueKind.Null &&
                (await Read(reviewer)).GetProperty("records").GetArrayLength() == 2, "The supervisor sees the wrong record.");

            // A correction replaces the entry and keeps it in the history. A newer plan ends the difference.
            var corrected = await Save("address", Address("2 Test Street", "4C"), "2026-11-03", "correction", expects: moved);
            var addresses = await Entries("address");
            Check(addresses.Length == 3 && (await Current("address")).GetProperty("id").GetString() == corrected &&
                addresses.Single(x => x.GetProperty("id").GetString() == moved).GetProperty("replaced").GetBoolean(), "The correction lost its history.");
            await Execute(admin, """
                INSERT INTO plan SELECT (jsonb_populate_record(p,'{"version":2,"signed_at":"2026-11-10T15:00:00Z","effective_from":"2026-11-10"}')).*
                FROM plan p WHERE p.id='M20-FAM-PLAN';
                """);
            Check(await Flag() == "same", "A plan signed after the move is still flagged.");
            await Save("address", Address("1 Test Street"), "2026-11-20", expects: corrected);
            Check(await Flag() == "different", "A second move is not flagged.");

            // Caregivers come and go. This gives nobody authority to sign.
            object Caregiver(string name, string phone = "212-555-0100") =>
                new { name, relationship = "parent", phone, contactNote = "After 3 PM", language = "Spanish", interpreter = "needed" };
            var authority = await Count(admin, "SELECT count(*) FROM decision_authority_review");
            var people = await Count(admin, "SELECT count(*) FROM person");
            var mother = await Save("caregiver", Caregiver("Avery Synthetic"), "2026-01-01");
            var aunt = await Save("caregiver", Caregiver("Blake Synthetic"), "2026-02-01");
            var phone = await Save("caregiver", Caregiver("Avery Synthetic", "212-555-0199"), "2026-11-05", subject: mother, expects: mother);
            await host.ExpectAsync(HttpStatusCode.Forbidden, coordinator, records,
                Body(NewId(), "caregiver", Caregiver("Nobody"), "2026-11-05", subject: NewId(), expects: mother), "An unknown caregiver was changed");
            var ended = await Save("caregiver", null, "2026-11-06", "end", aunt, aunt);
            await host.ConflictAsync("family_changed", coordinator, records, Body(NewId(), "caregiver", null, "2026-11-07", "end", aunt, aunt));
            var now = (await Entries("caregiver")).Where(x => x.GetProperty("current").GetBoolean()).ToDictionary(x => x.GetProperty("subject").GetString()!);
            Check(now.Count == 2 && now[mother].GetProperty("id").GetString() == phone && now[mother].GetProperty("details").GetProperty("phone").GetString() == "212-555-0199" &&
                now[aunt].GetProperty("id").GetString() == ended && now[aunt].GetProperty("change").GetString() == "end", "The caregivers are wrong.");
            Check(await Count(admin, "SELECT count(*) FROM decision_authority_review") == authority &&
                await Count(admin, "SELECT count(*) FROM person") == people, "A caregiver became a person who can sign.");

            var language = await Save("language", new { language = "Spanish" }, "2026-01-01");
            await Save("language", new { language = "Spanish and English" }, "2026-01-01", "correction", expects: language);
            Check((await Current("language")).GetProperty("details").GetProperty("language").GetString() == "Spanish and English", "The language is wrong.");

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M20-FAMILY", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            var saved = await Count(admin, $"SELECT count(*) FROM family_record WHERE case_id='{caseId}'");
            Check(saved == 10 && SectionIds(exported, "family_record").Length == saved, $"The export misses family records: {saved}");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, records, Body(NewId(), "language", new { language = "French" }, "2026-11-20"));

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain() AND c.relrowsecurity AND c.relforcerowsecurity
                    AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_family\_%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE target_kind='family_record')=(SELECT count(*) FROM family_record WHERE id NOT LIKE '5eed%')
                FROM pg_class c WHERE c.oid='family_record'::regclass
                """), "Unexpected privileges or audit history.");
            foreach (var change in new[] { "UPDATE family_record SET created_at=created_at", "DELETE FROM family_record", "TRUNCATE family_record CASCADE" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M20_FAMILY_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
