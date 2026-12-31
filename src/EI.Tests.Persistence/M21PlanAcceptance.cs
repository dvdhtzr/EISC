using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // The plan on design page 7 is entered by hand and matches DEMO-001. The family accepts
    // speech and declines another service, and only what it accepted can be staffed.
    private static async Task VerifyM21PlanAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M21-PLAN-COORD", other = "M21-PLAN-OTHER", reviewer = "M21-PLAN-REVIEW", second = "M21-PLAN-SECOND",
            twin = "M21-PLAN-TWIN", administrator = "M21-PLAN-ADMIN", caseId = "M21-PLAN-CASE", child = "M21-PLAN-CHILD";
        var root = $"/api/workspace/cases/{caseId}";
        string plan = root + "/plan", entries = plan + "/entries", documents = root + "/documents";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m21-plan-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"),
                    (twin, "supervisor"), (administrator, "admin")],
                () => Execute(admin, $$"""
                    -- The coordinator holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Planned','2024-03-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M21-PLAN-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','staffing'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{second}}','supervisor','documents_review'),
                        ('{{twin}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
            }
            async Task<string> File(string kind, string label)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(label)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(coordinator, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId = (string?)null, receivedOn = "2026-10-13" }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                return id;
            }
            async Task Verify(string id, string kind)
            {
                await Open(reviewer, id);
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind, requestId = (string?)null, finding = "Compared with the original" });
            }
            static object Authorization(string number, string from = "2026-10-12", string to = "2027-01-31", int units = 40) =>
                new { number, startsOn = from, endsOn = to, units };
            static object Service(string discipline, int? visits, int minutes, object? authorization, bool accepted = true, string mode = "home", string? location = null) =>
                new { discipline, accepted, weeklyVisits = visits, minutes, mode, location, authorization };
            object[] page7 =
            [
                Service("speech", 2, 30, Authorization("M21-SPCH")), Service("special_instruction", 2, 60, Authorization("M21-SI")),
                Service("service_coordination", null, 15, Authorization("M21-SC"), mode: "coordination"),
                Service("occupational_therapy", 1, 45, null, accepted: false)
            ];
            object Entry(string id, string document, object[]? services = null, string signed = "2026-10-12", string from = "2026-10-12",
                string? to = null, string[]? outcomes = null) => new
                {
                    id, documentId = document, signedOn = signed, effectiveFrom = from, effectiveTo = to,
                    outcomes = outcomes ?? ["Maya asks for a snack by pointing or with a word"], services = services ?? page7
                };
            string Review(string id) => $"{entries}/{id}/reviews";
            static object Decision(string id, string decision, string finding = "Every service matches the signed plan") => new { id, decision, finding };
            async Task<JsonElement> Shown(string actor, string id) => (await Ok(actor, plan)).GetProperty("entries").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id);
            Task<long> Records() => Count(admin, $"""
                SELECT (SELECT count(*) FROM plan WHERE case_id='{caseId}')+(SELECT count(*) FROM service WHERE case_id='{caseId}')
                    +(SELECT count(*) FROM "authorization" WHERE id LIKE 'M21-%')
                """);

            // The coordinator needs access to plans, which an administrator grants.
            Check((await host.SendAsync("", plan)).Status == HttpStatusCode.Unauthorized, "The plan is public.");
            await Forbidden(other, plan);
            var letter = await File("other", "Letter about the plan");
            await Verify(letter, "other");
            var signed = await File("family_plan", "Signed plan");
            Check(!(await Ok(coordinator, plan)).GetProperty("hasAccess").GetBoolean(), "The page does not say that access is missing.");
            await Forbidden(coordinator, entries, Entry(NewId(), signed));
            await Ok(administrator, $"/api/admin/cases/{caseId}/assignments", new { id = NewId(), scope = "plans", accountId = coordinator });
            var empty = await Ok(coordinator, plan);
            Check(empty.GetProperty("hasAccess").GetBoolean() && empty.GetProperty("canEnter").GetBoolean() && !empty.GetProperty("hasPlan").GetBoolean() &&
                !(await Ok(reviewer, plan)).GetProperty("canEnter").GetBoolean(), "The wrong person is offered the form.");

            // Only a document that a supervisor verified as the signed plan counts.
            await host.ConflictAsync("plan_document_unverified", coordinator, entries, Entry(NewId(), signed));
            await host.ConflictAsync("plan_document_unverified", coordinator, entries, Entry(NewId(), letter));
            await Verify(signed, "family_plan");
            Check((await Ok(coordinator, plan)).GetProperty("documents").EnumerateArray().Single().GetProperty("id").GetString() == signed,
                "The page offers other documents than the signed plan.");
            foreach (var actor in new[] { other, reviewer, twin }) await Forbidden(actor, entries, Entry(NewId(), signed));

            foreach (var bad in new[]
                {
                    Entry("bad", signed), Entry(NewId(), signed, outcomes: []), Entry(NewId(), signed, outcomes: ["  "]), Entry(NewId(), signed, services: []),
                    Entry(NewId(), signed, signed: "2026-08-31", from: "2026-09-01"), Entry(NewId(), signed, signed: "2099-01-01", from: "2099-01-01"),
                    Entry(NewId(), signed, from: "2026-10-11"), Entry(NewId(), signed, to: "2026-10-11"),
                    Entry(NewId(), signed, [Service("dentistry", 1, 30, null)]), Entry(NewId(), signed, [Service("speech", 0, 30, null)]),
                    Entry(NewId(), signed, [Service("speech", null, 30, null)]), Entry(NewId(), signed, [Service("speech", 1, 0, null)]),
                    Entry(NewId(), signed, [Service("speech", 1, 30, null, mode: "coordination")]), Entry(NewId(), signed, [Service("speech", 1, 30, null, mode: "community")]),
                    Entry(NewId(), signed, [Service("speech", 1, 30, null, accepted: false)]),
                    Entry(NewId(), signed, [Service("speech", 1, 30, null), Service("physical_therapy", 1, 30, Authorization("M21-BAD"), accepted: false)]),
                    Entry(NewId(), signed, [Service("speech", 1, 30, Authorization("M21-BAD", to: "2026-10-01"))]),
                    Entry(NewId(), signed, [Service("speech", 1, 30, Authorization("M21-BAD", units: 0))]),
                    Entry(NewId(), signed, [Service("speech", 1, 30, Authorization("M21-BAD")), Service("physical_therapy", 1, 30, Authorization("M21-BAD"))])
                })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, entries, bad, "An invalid plan was accepted: " + JsonSerializer.Serialize(bad));
            await host.ConflictAsync("plan_authorization_used", coordinator, entries,
                Entry(NewId(), signed, [Service("speech", 2, 30, Authorization("AUTH-SPCH-001"))]));

            // An entry has no effect, and a rejected one can be entered again.
            var first = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await Ok(coordinator, entries, Entry(first, signed, [Service("speech", 3, 30, null)]));
            await host.ConflictAsync("plan_save_reused", coordinator, entries, Entry(first, signed));
            await host.ConflictAsync("plan_pending", coordinator, entries, Entry(NewId(), signed));
            Check(await Records() == 0 && (await Shown(coordinator, first)).GetProperty("status").GetString() == "pending" &&
                (await Ok(second, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray().Single(x =>
                    x.GetProperty("caseId").GetString() == caseId).GetProperty("plans").GetInt32() == 1, "The entry took effect, or the supervisor is not told.");
            foreach (var actor in new[] { other, coordinator, twin }) await Forbidden(actor, Review(first), Decision(NewId(), "approved"));
            await host.ConflictAsync("document_not_opened", second, Review(first), Decision(NewId(), "rejected", "The plan says two visits"));
            await Open(second, signed);
            await host.ExpectAsync(HttpStatusCode.BadRequest, second, Review(first), Decision(NewId(), "maybe"), "An unknown decision was accepted");
            await Ok(second, Review(first), Decision(NewId(), "rejected", "The plan says two visits"));
            Check(await Records() == 0 && (await Ok(coordinator, plan)).GetProperty("canEnter").GetBoolean(), "A rejected plan has an effect.");

            // The approval creates everything once.
            var entered = NewId();
            await Ok(coordinator, entries, Entry(entered, signed));
            var approval = NewId();
            var approvals = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => host.SendAsync(second, Review(entered), Decision(approval, "approved"))));
            Check(approvals.All(x => x.Status == HttpStatusCode.OK), "The plan was not approved.");
            await host.ConflictAsync("plan_save_reused", second, Review(entered), Decision(approval, "rejected"));
            await host.ConflictAsync("plan_decided", second, Review(entered), Decision(NewId(), "rejected"));
            await host.ConflictAsync("plan_exists", coordinator, entries, Entry(NewId(), signed));
            Check(await Records() == 7, "The approval did not create one plan, three services and three authorizations.");
            Check(await True(admin, $"""
                WITH x AS (SELECT s.case_id,p.version,(p.signed_at AT TIME ZONE 'America/New_York')::date AS signed,p.effective_from,p.effective_to,
                        s.discipline,s.frequency,s.duration_minutes,s.mode,s.location,z.version AS z_version,z.start_date,z.end_date,z.balance_units,
                        s.first_visit_on IS NULL OR s.case_id='DEMO-001' AS no_visit
                    FROM service s JOIN plan p ON p.agency_id=s.agency_id AND p.id=s.plan_id AND p.version=s.plan_version
                    JOIN "authorization" z ON z.agency_id=s.agency_id AND z.service_id=s.id AND z.id=s.authorization_id AND z.version=s.authorization_version
                    WHERE s.case_id='{caseId}' OR s.id IN ('SVC-SPCH-001','SVC-SI-001','SVC-SC-001'))
                SELECT count(*)=6 AND bool_and(no_visit) AND count(DISTINCT (to_jsonb(x)-'case_id')::text)=3 FROM x
                """), "The entered plan differs from DEMO-001.");
            Check(await True(admin, $"""
                SELECT count(*)=0 FROM event WHERE case_id='{caseId}' AND kind='first_visit' OR case_id='{caseId}' AND kind LIKE '%delivery%'
                """) && await Count(admin, $"SELECT count(*) FROM task WHERE case_id='{caseId}'") == 0, "The plan recorded a visit or a task.");

            // Only the accepted services can be staffed.
            var services = (await Ok(coordinator, root + "/staffing")).GetProperty("decision").GetProperty("services").EnumerateArray().ToArray();
            var speech = services.Single(x => x.GetProperty("discipline").GetString() == "speech").GetProperty("planning");
            // The authorization of DEMO-001 ends on this day.
            var running = string.CompareOrdinal((await Ok(coordinator, plan)).GetProperty("today").GetString(), "2027-01-31") <= 0;
            Check(!services.Any(x => x.GetProperty("discipline").GetString() == "occupational_therapy") &&
                speech.GetProperty("authorizationId").GetString() == "M21-SPCH" && speech.GetProperty("canPrepareStaffing").GetBoolean() == running,
                "The declined service can be staffed, or speech cannot.");
            var shown = await Shown(reviewer, entered);
            Check(shown.GetProperty("services").EnumerateArray().Count(x => !x.GetProperty("accepted").GetBoolean()) == 1 &&
                shown.GetProperty("outcomes").GetArrayLength() == 1 && shown.GetProperty("review").GetProperty("by").GetString() == second,
                "The page misses the declined service, the outcome or the approval.");

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M21-PLAN", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "plan_entry").Order().SequenceEqual(new[] { first, entered }.Order()) &&
                SectionIds(exported, "plan_entry_review").Contains(approval), "The export misses the entered plan.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, entries, Entry(NewId(), signed));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain() AND bool_and(c.relrowsecurity AND c.relforcerowsecurity
                    AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE'))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_plan\_entry%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                FROM pg_class c WHERE c.oid IN ('plan_entry'::regclass,'plan_entry_review'::regclass)
                """), "Unexpected privileges or audit history.");
            foreach (var table in new[] { "plan_entry", "plan_entry_review" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table}" })
                    await Reject<PostgresException>(() => Execute(admin, change));

            Console.WriteLine("M21_PLAN_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, true);
        }
    }
}
