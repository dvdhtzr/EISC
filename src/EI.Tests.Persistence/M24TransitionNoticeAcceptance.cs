using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Tests 1 and 2 of M24. The district (CPSE) notification is refused until 30 full calendar days have passed since
    // the notice to the parent; after that, with no objection, it is allowed. A written objection blocks only the
    // notification (T07): the rest of the transition, and closing, go on.
    private static async Task VerifyM24TransitionNoticeAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M24-NOT-COORD", reviewer = "M24-NOT-REVIEW", outsider = "M24-NOT-OUT",
            waiting = "M24-NOT-WAIT", ready = "M24-NOT-READY";
        static string Page(string caseId) => $"/api/workspace/cases/{caseId}/transition";
        static string Closing(string caseId) => $"/api/workspace/cases/{caseId}/closing";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m24-notice-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','M24-NOT-CHILD-1','child',true,'Ari Notice','{{today.AddYears(-3).AddMonths(4):yyyy-MM-dd}}','TEST',now()),
                        ('AGY-A','M24-NOT-CHILD-2','child',true,'Bo Notice','{{today.AddYears(-3).AddMonths(4):yyyy-MM-dd}}','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',x.id,'child_id',x.child,'ei_number',x.id,
                        'referral_date','{{Day(-300)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).*
                    FROM "case" c CROSS JOIN (VALUES ('{{waiting}}','M24-NOT-CHILD-1'),('{{ready}}','M24-NOT-CHILD-2')) x(id,child) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope||'-'||k,k,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','transition'),
                        ('{{outsider}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope)
                    CROSS JOIN (VALUES ('{{waiting}}'),('{{ready}}')) c(k);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid entry was accepted: " + JsonSerializer.Serialize(body));
            async Task<string> Status(string caseId) => (await Ok(reviewer, Page(caseId))).GetProperty("notification").GetProperty("status").GetString()!;
            async Task<string[]> Blockers(string caseId, string operation) =>
                [.. (await Ok(coordinator, Closing(caseId))).GetProperty("steps").EnumerateArray()
                    .Single(s => s.GetProperty("operation").GetString() == operation).GetProperty("blockers").EnumerateArray().Select(b => b.GetString()!)];
            // The database refuses the notification on every path. A permitted one stops later, at its missing evidence.
            async Task<string> Guard(string caseId)
            {
                try
                {
                    await Execute(admin, $$"""
                        INSERT INTO case_completion_action(agency_id,id,case_id,stream_id,operation,evidence_id,event_id,actor_id,request_hash,result_json,created_by,created_at)
                        VALUES ('AGY-A',repeat('a',64),'{{caseId}}','record_cpse_notification','record_cpse_notification','NONE','NONE','{{coordinator}}',
                            repeat('b',64),'{}','{{coordinator}}',now())
                        """);
                }
                catch (PostgresException error) { return error.SqlState == "23514" ? error.MessageText : error.SqlState; }
                throw new InvalidOperationException("A notification without evidence was stored.");
            }
            object Notice(string id, string on, string method = "in_person") => new { id, givenOn = on, method, note = (string?)null };
            object Objection(string id, string on) => new { id, receivedOn = on, signedBy = "Parent", note = "We do not want the district told" };

            await Forbidden(outsider, Page(waiting));
            var shown = await Ok(reviewer, Page(waiting));
            Check(!shown.GetProperty("records").GetBoolean() && await Status(waiting) == "transition_notice_required", $"The page is shown wrongly: {shown}");
            Check((await Blockers(waiting, "record_cpse_notification")).Contains("transition_notice_required"), "The district can be notified without a notice.");
            Check((await Guard(waiting)).Contains("transition_notice_required"), "The database stored a notification without a notice.");

            // Test 1: a notice 30 days ago is not enough; 31 days ago is.
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, Page(waiting) + "/notices", Notice(NewId(), Day(-30)));
            foreach (var body in new[] { Notice("short", Day(-30)), Notice(NewId(), Day(1)), Notice(NewId(), Day(-301)), Notice(NewId(), Day(-30), "fax") })
                await Invalid(coordinator, Page(waiting) + "/notices", body);
            var notice = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Page(waiting) + "/notices", Notice(notice, Day(-30)));
            await host.ConflictAsync("transition_notice_reused", coordinator, Page(waiting) + "/notices", Notice(notice, Day(-31)));
            var period = (await Ok(reviewer, Page(waiting))).GetProperty("notification");
            Check(period.GetProperty("status").GetString() == "objection_period_running" && period.GetProperty("allowedFrom").GetString() == Day(1),
                $"Thirty days after the notice is still inside the period: {period}");
            Check((await Blockers(waiting, "record_cpse_notification")).Contains("objection_period_running") &&
                (await Guard(waiting)).Contains("objection_period_running"), "The district can be notified inside the 30 days.");
            await Ok(coordinator, Page(ready) + "/notices", Notice(NewId(), Day(-31), "mail"));
            var allowed = await Blockers(ready, "record_cpse_notification");
            Check(await Status(ready) == "allowed" && allowed.Contains("notification_evidence_required") && !allowed.Any(b => b.Contains("objection") || b.Contains("notice"))
                && await Guard(ready) == "23503", $"The district cannot be notified after 30 full days: {string.Join(",", allowed)}");

            // Test 2: a written objection blocks the notification only. Closing no longer waits for a notification.
            await Invalid(coordinator, Page(ready) + "/objections", Objection(NewId(), Day(1)));
            var objection = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Page(ready) + "/objections", Objection(objection, Day()));
            await host.ConflictAsync("transition_objection_reused", coordinator, Page(ready) + "/objections", Objection(objection, Day(-1)));
            Check(await Status(ready) == "written_objection" && (await Blockers(ready, "record_cpse_notification")).Contains("written_objection")
                && (await Guard(ready)).Contains("written_objection"), "A written objection does not block the notification.");
            var closure = await Blockers(ready, "close_ei");
            Check(!closure.Contains("notification_required") && !closure.Contains("written_objection") &&
                !(await Blockers(ready, "plan_transition")).Contains("written_objection"), $"A written objection blocks more than the notification: {string.Join(",", closure)}");
            await Ok(coordinator, Page(ready) + "/notices", Notice(NewId(), Day()));
            Check(await Status(ready) == "written_objection", "A new notice lifted the objection.");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var tables = new[] { "transition_notice", "transition_objection" };
            foreach (var caseId in new[] { waiting, ready })
            {
                var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M24-NOTICE-" + caseId, "internal_review", "Synthetic lead"), CancellationToken.None);
                var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
                foreach (var table in tables)
                    Check(SectionIds(exported, table).Length == await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"),
                        $"The export does not hold every {table}.");
            }
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{waiting}'");
            await host.ConflictAsync("document_case_closed", coordinator, Page(waiting) + "/objections", Objection(NewId(), Day()));
            Check(!(await Ok(coordinator, Page(waiting))).GetProperty("records").GetBoolean(), "A closed case can be changed.");

            foreach (var change in new[] { "UPDATE transition_notice SET note=note", "DELETE FROM transition_objection", "TRUNCATE transition_notice" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, $"""
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['{string.Join("','", tables)}']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_transition_(read|notice|objection|access|view|writer|gate_on|notification_gate)$'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('{string.Join("','", tables)}'))
                        =(SELECT count(*) FROM transition_notice)+(SELECT count(*) FROM transition_objection)
                """), "Unexpected transition privileges or audit history.");
            await Console.Out.WriteLineAsync("M24_TRANSITION_NOTICE_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
