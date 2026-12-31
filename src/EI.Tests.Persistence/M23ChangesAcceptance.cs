using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // T10: a parent asks to reduce speech from twice weekly to once. The request, its routing and the decision are
    // recorded, and the authorization stays as it is until an official change takes effect. A return or a denial
    // gets a reason and a rights follow-up, and the coordinator's queue shows what is still open.
    private static async Task VerifyM23ChangesAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M23-CHG-COORD", other = "M23-CHG-OTHER", reviewer = "M23-CHG-REVIEW", outsider = "M23-CHG-OUT",
            caseId = "M23-CHG-CASE", child = "M23-CHG-CHILD", speech = "M23-CHG-SPEECH", instruction = "M23-CHG-SI";
        const string root = $"/api/workspace/cases/{caseId}/changes", requests = root + "/requests";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m23-changes-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (outsider, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Change','2024-03-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M23-CHG-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{other}}','coordinator','plans'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M23-CHG-PLAN','{{caseId}}',1,'2026-10-12T04:00:00Z','2026-10-12','2027-04-11',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M23-CHG-PLAN',1,'speech','2x weekly',30,'home','home','accepted_no_first_visit','TEST',now()),
                        ('AGY-A','{{instruction}}','{{caseId}}','M23-CHG-PLAN',1,'special_instruction','2x weekly',60,'home','home','accepted_no_first_visit','TEST',now());
                    INSERT INTO "authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                    VALUES ('AGY-A','M23-CHG-AUTH',1,'{{speech}}','2026-10-12','2027-04-11',48,'TEST',now());
                    UPDATE service SET authorization_id='M23-CHG-AUTH',authorization_version=1 WHERE id='{{speech}}';
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string path, object body) =>
                Check((await host.SendAsync(coordinator, path, body)).Status == HttpStatusCode.BadRequest, "An invalid change was accepted: " + JsonSerializer.Serialize(body));
            static object Request(string id, string? service = speech, string kind = "frequency", int? visits = 1, string? discipline = null,
                string asked = "2026-12-01", string wanted = "2027-01-04", string reason = "The parent says two visits a week are too tiring") =>
                new { id, serviceId = service, kind, discipline, askedBy = "Parent, Avery Change", askedOn = asked, reason,
                    currentDelivery = "Two speech visits a week at home", requested = "One speech visit a week", weeklyVisits = visits,
                    familyPriority = "Fewer visits during the winter", wantedFrom = wanted };
            static object Step(string step, string on, string? reference = null, string? note = null, string? rights = null) =>
                new { step, occurredOn = on, reference, note, rightsFollowUp = rights };
            string Steps(string id) => $"{requests}/{id}/steps";
            async Task<JsonElement> Item(string actor, string id) => (await Ok(actor, root)).GetProperty("requests").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id);
            async Task<string[]> Attention() => [.. (await Ok(coordinator, "/api/workspace/queue")).GetProperty("attention").EnumerateArray()
                .Where(x => x.GetProperty("caseId").GetString() == caseId).Select(x => x.GetProperty("kind").GetString()!)];
            const string authorized = """
                SELECT jsonb_build_object('a',(SELECT jsonb_agg(to_jsonb(x) ORDER BY id,version) FROM "authorization" x WHERE service_id LIKE 'M23-CHG-%'),
                    's',(SELECT jsonb_agg(to_jsonb(x) ORDER BY id) FROM service x WHERE case_id='M23-CHG-CASE'),
                    'p',(SELECT jsonb_agg(to_jsonb(x) ORDER BY id,version) FROM plan x WHERE case_id='M23-CHG-CASE'))::text
                """;
            var before = (string?)await Scalar(admin, authorized);

            // Coordinators with access to plans and supervisors read. Only the coordinator of the case records.
            Check((await host.SendAsync("", root)).Status == HttpStatusCode.Unauthorized, "The changes are public.");
            await Forbidden(outsider, root);
            var view = await Ok(reviewer, root);
            Check(view.GetProperty("plan").GetProperty("version").GetInt32() == 1 && view.GetProperty("services").GetArrayLength() == 2 &&
                !view.GetProperty("records").GetBoolean() && (await Ok(coordinator, root)).GetProperty("records").GetBoolean(), $"The plan is shown wrongly: {view}");
            var reduction = NewId();
            foreach (var actor in new[] { other, reviewer, outsider }) await Forbidden(actor, requests, Request(reduction));

            foreach (var body in new[]
            {
                Request("short"), Request(NewId(), kind: "address"), Request(NewId(), visits: null), Request(NewId(), visits: 15),
                Request(NewId(), service: null), Request(NewId(), service: "M23-CHG-NONE"), Request(NewId(), asked: "2099-01-01"),
                Request(NewId(), wanted: "2026-11-30"), Request(NewId(), reason: "short"), Request(NewId(), kind: "supplemental_evaluation", visits: null),
                Request(NewId(), kind: "provider", visits: 1)
            }) await Invalid(requests, body);

            // The same save twice is one request. Other content under the same id is refused.
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, requests, Request(reduction));
            await host.ConflictAsync("change_request_reused", coordinator, requests, Request(reduction, visits: 0 + 2));
            await host.ConflictAsync("change_request_open", coordinator, requests, Request(NewId()));
            var item = await Item(coordinator, reduction);
            Check(item.GetProperty("status").GetString() == "requested" && item.GetProperty("open").GetBoolean() &&
                item.GetProperty("next").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["submitted"]), $"The request is shown wrongly: {item}");
            Check((await Attention()).Contains("plan_change_decision"), "The request opened no task in the queue.");

            // Routing and the decision, in order. Pending stays pending.
            await host.ConflictAsync("change_out_of_order", coordinator, Steps(reduction), Step("approved", Day(), "EIOD-1"));
            await Invalid(Steps(reduction), Step("submitted", Day()));
            await Invalid(Steps(reduction), Step("submitted", "2026-11-30", "EIOD-1"));
            await Invalid(Steps(reduction), Step("submitted", "2099-01-01", "EIOD-1"));
            await Invalid(Steps(reduction), Step("on_hold", Day(), "EIOD-1"));
            await Forbidden(reviewer, Steps(reduction), Step("submitted", Day(), "EIOD-1"));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Steps(reduction), Step("submitted", Day(), "EIOD-1"));
            await host.ConflictAsync("change_step_recorded", coordinator, Steps(reduction), Step("submitted", Day(), "EIOD-2"));
            await Ok(coordinator, Steps(reduction), Step("pending", Day(), note: "The EIOD asked for the progress report"));
            Check((await Item(coordinator, reduction)).GetProperty("status").GetString() == "pending" && (await Attention()).Contains("plan_change_decision"),
                "Pending does not stay open.");
            await Invalid(Steps(reduction), Step("denied", Day(), note: "Not supported by the progress report"));
            await Invalid(Steps(reduction), Step("denied", Day(), rights: "Explain mediation and an impartial hearing"));

            // An approval is a record. It changes no authorization, service or plan (T10).
            await Ok(coordinator, Steps(reduction), Step("approved", Day(), "EIOD-DEC-1"));
            item = await Item(reviewer, reduction);
            Check(item.GetProperty("status").GetString() == "approved" && item.GetProperty("next").GetArrayLength() == 0 &&
                !item.GetProperty("open").GetBoolean() && item.GetProperty("steps").GetArrayLength() == 3, $"The approval is shown wrongly: {item}");
            await host.ConflictAsync("change_out_of_order", coordinator, Steps(reduction), Step("denied", Day(), note: "Changed the decision", rights: "Explain the rights"));
            Check((string?)await Scalar(admin, authorized) == before, "An approved request changed the authorization, the service or the plan.");
            var queue = await Attention();
            Check(queue.Contains("plan_change_official") && !queue.Contains("plan_change_decision"), "The queue does not wait for the official change.");

            // A denial gets a reason and a rights follow-up, and stays open until the family is told.
            var denied = NewId();
            await Ok(coordinator, requests, Request(denied, instruction, "setting", null, reason: "The parent wants visits at daycare instead"));
            await Ok(coordinator, Steps(denied), Step("submitted", Day(), "EIOD-3"));
            await host.ConflictAsync("change_out_of_order", coordinator, Steps(denied), Step("family_informed", Day(), note: "Told the parent by phone"));
            await Ok(coordinator, Steps(denied), Step("denied", Day(), note: "Daycare is not a natural setting for this child", rights: "Explain mediation and an impartial hearing"));
            Check((await Item(coordinator, denied)).GetProperty("next").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["family_informed"]) &&
                (await Attention()).Contains("plan_change_rights"), "The rights follow-up is missing.");
            await Ok(coordinator, Steps(denied), Step("family_informed", Day(), note: "Told the parent by phone and sent the rights notice"));
            Check(!(await Attention()).Contains("plan_change_rights") && !(await Item(coordinator, denied)).GetProperty("open").GetBoolean(),
                "The rights follow-up stays open.");

            // A supplemental evaluation names its discipline and no service.
            var supplemental = NewId();
            await Ok(coordinator, requests, Request(supplemental, null, "supplemental_evaluation", null, "occupational_therapy", reason: "The evaluator suggests an OT evaluation"));
            Check((await Item(reviewer, supplemental)).GetProperty("discipline").GetString() == "occupational_therapy", "The discipline is missing.");
            Check((string?)await Scalar(admin, authorized) == before, "A request changed the plan.");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M23-CHANGES", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var table in new[] { "plan_change_request", "plan_change_step" })
                Check(SectionIds(records, table).Length > 0 && SectionIds(records, table).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {table}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, requests, Request(NewId(), instruction, "provider", null));
            await host.ConflictAsync("document_case_closed", coordinator, Steps(supplemental), Step("submitted", Day(), "EIOD-4"));
            Check(!(await Ok(coordinator, root)).GetProperty("records").GetBoolean(), "A closed case can be changed.");
            Check(!(await Attention()).Contains("plan_change_decision"), "A closed case stays in the queue.");

            foreach (var change in new[] { "UPDATE plan_change_request SET reason=reason", "DELETE FROM plan_change_step", "TRUNCATE plan_change_request CASCADE" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['plan_change_request','plan_change_step']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_plan_change_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('plan_change_requested','plan_change_step'))
                        =(SELECT count(*) FROM plan_change_request)+(SELECT count(*) FROM plan_change_step)
                """), "Unexpected change privileges or audit history.");
            await Console.Out.WriteLineAsync("M23_CHANGES_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
