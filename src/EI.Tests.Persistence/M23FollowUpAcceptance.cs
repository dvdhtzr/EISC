using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Tests 3 and 4 of M23: a plan that ends in 15 days with no review booked reaches the coordinator's and the
    // supervisor's queues, and is late from 14 days. Progress reports are tracked from asked to received. Withdrawing
    // speech consent raises a task due the same day for speech only.
    private static async Task VerifyM23FollowUpAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M23-FUP-COORD", reviewer = "M23-FUP-REVIEW", outsider = "M23-FUP-OUT", caseId = "M23-FUP-CASE",
            child = "M23-FUP-CHILD", speech = "M23-FUP-SPEECH", instruction = "M23-FUP-SI";
        const string root = $"/api/workspace/cases/{caseId}", page = root + "/follow-up", reviews = page + "/reviews", reports = page + "/reports";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m23-follow-up-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        var annualDue = Day(15);
        var sixMonthDue = today.AddDays(15).AddMonths(-6).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Ari Follow','2024-03-04','TEST',now()),
                        ('AGY-A','M23-FUP-PARENT','parent',true,'Sam Follow','1990-01-01','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M23-FUP-100',
                        'referral_date','2025-12-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{coordinator}}','coordinator','consents'),
                        ('{{outsider}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M23-FUP-PLAN','{{caseId}}',1,now()-interval '350 days','{{Day(-350)}}','{{annualDue}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M23-FUP-PLAN',1,'speech','2x weekly',30,'home','home','accepted_no_first_visit','TEST',now()),
                        ('AGY-A','{{instruction}}','{{caseId}}','M23-FUP-PLAN',1,'special_instruction','2x weekly',60,'home','home','accepted_no_first_visit','TEST',now());
                    INSERT INTO consent(agency_id,id,case_id,service_id,purpose,recipients,fields,channel,signer_id,signed_at,version,evidence_blob_id,created_by,created_at)
                    SELECT 'AGY-A',x.id,'{{caseId}}',x.service,'service_start',ARRAY['coordinator'],ARRAY['service_needs'],'written',
                        'M23-FUP-PARENT',now()-interval '340 days',1,document_blob_id,'TEST',now()
                    FROM plan CROSS JOIN (VALUES ('M23-FUP-CONSENT','{{speech}}'),('M23-FUP-CONSENT-SI','{{instruction}}')) x(id,service) WHERE plan.id='IFSP-001';
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid entry was accepted: " + JsonSerializer.Serialize(body));
            async Task<(string Kind, string? Service, string Priority, string? Due)[]> Attention() =>
                [.. (await Ok(coordinator, "/api/workspace/queue")).GetProperty("attention").EnumerateArray()
                    .Where(x => x.GetProperty("caseId").GetString() == caseId)
                    .Select(x => (x.GetProperty("kind").GetString()!, x.GetProperty("serviceId").GetString(), x.GetProperty("priority").GetString()!,
                        x.GetProperty("dueOn").GetString()))];
            async Task<JsonElement> Supervised() => (await Ok(reviewer, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray()
                .Single(x => x.GetProperty("caseId").GetString() == caseId);
            static object Review(string id, string kind, string step, string on, string? note = null) => new { id, kind, step, occurredOn = on, note };

            // Both reviews are due: the yearly one on the last day of the plan, the six-month one six months before.
            var view = await Ok(coordinator, page);
            var due = view.GetProperty("reviews").EnumerateArray().ToDictionary(x => x.GetProperty("kind").GetString()!, x => x);
            Check(due["annual"].GetProperty("dueOn").GetString() == annualDue && due["six_month"].GetProperty("dueOn").GetString() == sixMonthDue &&
                due["annual"].GetProperty("status").GetString() == "due" && due["six_month"].GetProperty("status").GetString() == "late" &&
                view.GetProperty("records").GetBoolean() && view.GetProperty("followsConsent").GetBoolean(), $"The reviews are shown wrongly: {view}");
            var queue = await Attention();
            Check(queue.Contains(("plan_review_due", null, "upcoming", annualDue)) && queue.Contains(("plan_review_due", null, "overdue", sixMonthDue)) &&
                queue.Length == 2, $"The coordinator's queue is wrong: {string.Join(",", queue)}");
            var supervised = await Supervised();
            Check(supervised.GetProperty("reviews").GetInt32() == 2 && supervised.GetProperty("reviewsLate").GetInt32() == 1, $"The supervisor's queue is wrong: {supervised}");
            var read = await Ok(reviewer, page);
            Check(!read.GetProperty("records").GetBoolean() && read.GetProperty("reviews").GetArrayLength() == 2, "The supervisor cannot read the reviews.");
            Check(!(await Ok(outsider, page)).GetProperty("hasAccess").GetBoolean(), "Another coordinator reads the reviews.");

            // Booking takes a review out of the queue. Once the date has passed, the queue asks for the outcome.
            var annual = NewId();
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, reviews, Review(annual, "annual", "booked", Day(10)));
            foreach (var body in new[] { Review("short", "annual", "booked", Day(10)), Review(annual, "quarterly", "booked", Day(10)),
                Review(annual, "annual", "planned", Day(10)), Review(annual, "annual", "booked", "2020-01-01"), Review(annual, "annual", "held", Day(1)) })
                await Invalid(coordinator, reviews, body);
            await host.ConflictAsync("review_not_booked", coordinator, reviews, Review(annual, "annual", "held", Day()));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, reviews, Review(annual, "annual", "booked", Day(10)));
            await host.ConflictAsync("review_step_reused", coordinator, reviews, Review(annual, "annual", "booked", Day(11)));
            await host.ConflictAsync("review_step_recorded", coordinator, reviews, Review(NewId(), "annual", "booked", Day(11)));
            await Ok(coordinator, reviews, Review(NewId(), "six_month", "booked", Day(-2), "Meeting at home with the provider"));
            queue = await Attention();
            Check(queue.SequenceEqual([("plan_review_record", null, "review", Day(-2))]), $"Booked reviews stay in the queue: {string.Join(",", queue)}");
            supervised = await Supervised();
            Check(supervised.GetProperty("reviews").GetInt32() == 0 && supervised.GetProperty("reviewsLate").GetInt32() == 0, "The supervisor still sees booked reviews.");
            await Invalid(coordinator, reviews, Review(NewId(), "six_month", "held", Day(-3), "The review was held with the family"));
            await Ok(coordinator, reviews, Review(NewId(), "six_month", "held", Day(-2), "The review was held with the family"));
            Check((await Attention()).Length == 0, "A held review stays in the queue.");

            // A progress report is asked for, then received.
            var report = NewId();
            object Asked(string id, string service = speech, string on = "") => new { id, serviceId = service, askedOf = "Synthetic Speech Agency",
                askedOn = on == "" ? Day(-5) : on, reason = "For the six-month review" };
            await Forbidden(reviewer, reports, Asked(report));
            foreach (var body in new[] { Asked("short"), Asked(report, "M23-OTHER"), Asked(report, on: Day(1)) }) await Invalid(coordinator, reports, body);
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, reports, Asked(report));
            await host.ConflictAsync("report_reused", coordinator, reports, Asked(report, instruction));
            var receipt = new { receivedOn = Day(-1), note = "Report on progress toward the speech outcomes" };
            await Invalid(coordinator, $"{reports}/{report}/receipt", new { receivedOn = Day(-6), note = receipt.note });
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, $"{reports}/{report}/receipt", receipt);
            await host.ConflictAsync("report_received", coordinator, $"{reports}/{report}/receipt", new { receivedOn = Day(), note = receipt.note });
            var shown = (await Ok(reviewer, page)).GetProperty("reports")[0];
            Check(shown.GetProperty("status").GetString() == "received" && shown.GetProperty("receivedOn").GetString() == Day(-1), $"The report is shown wrongly: {shown}");

            // Withdrawing speech consent raises a task the same day for speech, and leaves special instruction alone.
            await Ok(coordinator, $"{root}/consents/M23-FUP-CONSENT/withdrawals", new { id = NewId(), toldOn = Day(-3), source = "Parent, by phone" });
            queue = await Attention();
            Check(queue.SequenceEqual([("consent_withdrawn", speech, "due_today", Day())]), $"The withdrawal task is wrong: {string.Join(",", queue)}");
            var withdrawn = (await Ok(coordinator, page)).GetProperty("withdrawals").EnumerateArray().Single();
            Check(withdrawn.GetProperty("serviceId").GetString() == speech && withdrawn.GetProperty("withdrawnOn").GetString() == Day(-3) &&
                withdrawn.GetProperty("followUp").ValueKind == JsonValueKind.Null, $"The withdrawal is shown wrongly: {withdrawn}");
            Check((await Ok(reviewer, page)).GetProperty("withdrawals").GetArrayLength() == 0, "A supervisor without consent access sees the withdrawal.");
            var followUp = $"{page}/withdrawals/M23-FUP-CONSENT";
            object Done(string on, params string[] actions) => new { doneOn = on, actions, note = "Visits stop until the family signs again" };
            await Forbidden(reviewer, followUp, Done(Day(), "provider_told"));
            await Forbidden(coordinator, $"{page}/withdrawals/M23-FUP-CONSENT-SI", Done(Day(), "provider_told"));
            foreach (var body in new[] { Done(Day(), "nothing"), Done(Day()), Done(Day(-4), "provider_told"), Done(Day(1), "provider_told") })
                await Invalid(coordinator, followUp, body);
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, followUp, Done(Day(), "provider_told", "visits_stopped"));
            await host.ConflictAsync("follow_up_reused", coordinator, followUp, Done(Day(), "provider_told"));
            Check((await Attention()).Length == 0, "The withdrawal task stays open after its follow-up.");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M23-FOLLOW-UP", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            var tables = new[] { "plan_review_step", "progress_report_request", "progress_report_receipt", "consent_withdrawal_follow_up" };
            foreach (var table in tables)
                Check(SectionIds(exported, table).Length > 0 && SectionIds(exported, table).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {table}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, reports, Asked(NewId()));
            Check((await Attention()).Length == 0 && (await Ok(coordinator, page)).GetProperty("reviews").GetArrayLength() == 2, "A closed case cannot be read.");

            foreach (var change in new[] { "UPDATE plan_review_step SET note=note", "DELETE FROM progress_report_receipt",
                "TRUNCATE consent_withdrawal_follow_up", "DELETE FROM progress_report_request" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, $"""
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['{string.Join("','", tables)}']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_follow_up_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('plan_review_step','progress_report_request','progress_report_receipt','consent_withdrawal_follow_up'))
                        =(SELECT count(*) FROM plan_review_step)+(SELECT count(*) FROM progress_report_request)+(SELECT count(*) FROM progress_report_receipt)
                        +(SELECT count(*) FROM consent_withdrawal_follow_up)
                """), "Unexpected follow-up privileges or audit history.");
            await Console.Out.WriteLineAsync("M23_FOLLOW_UP_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
