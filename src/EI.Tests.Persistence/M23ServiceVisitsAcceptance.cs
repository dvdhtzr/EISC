using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Tests 5 and 6 of M23. A draft start-status form does not count as filed, and only a service with a verified first
    // visit can be filed (EI-09). Two missed visits stay missed when the service resumes: only a make-up visit tied to
    // each one makes it up (EI-11). Provider leave that has not begun is planned, not an interruption (EI-07).
    private static async Task VerifyM23ServiceVisitsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M23-SVC-COORD", reviewer = "M23-SVC-REVIEW", outsider = "M23-SVC-OUT", caseId = "M23-SVC-CASE",
            child = "M23-SVC-CHILD", speech = "M23-SVC-SPEECH", therapy = "M23-SVC-OT", instruction = "M23-SVC-SI";
        const string page = $"/api/workspace/cases/{caseId}/service-visits", start = page + "/start-status", leave = page + "/leave",
            missed = page + "/missed", resumptions = page + "/resumptions";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m23-visits-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Kit Visits','2024-03-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M23-SVC-100',
                        'referral_date','{{Day(-120)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{outsider}}','coordinator','events'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M23-SVC-PLAN','{{caseId}}',1,now()-interval '60 days','{{Day(-60)}}','{{Day(300)}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
                    VALUES ('AGY-A','M23-SVC-VISIT','{{caseId}}','first_visit','{{coordinator}}','in_person','[]','{{Day(-7)}}T15:00:00Z',now(),'{{coordinator}}',now());
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,
                        first_visit_on,first_visit_evidence_event_id,created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M23-SVC-PLAN',1,'speech','1x weekly',30,'daycare','daycare','accepted_no_first_visit',
                            '{{Day(-7)}}','M23-SVC-VISIT','TEST',now()),
                        ('AGY-A','{{therapy}}','{{caseId}}','M23-SVC-PLAN',1,'occupational_therapy','1x weekly',30,'home','home','accepted_no_first_visit',
                            NULL,NULL,'TEST',now()),
                        ('AGY-A','{{instruction}}','{{caseId}}','M23-SVC-PLAN',1,'special_instruction','2x weekly',45,'home','home','accepted_no_first_visit',
                            NULL,NULL,'TEST',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid entry was accepted: " + JsonSerializer.Serialize(body));
            async Task<(string Kind, string? Service, string Priority)[]> Attention() =>
                [.. (await Ok(coordinator, "/api/workspace/queue")).GetProperty("attention").EnumerateArray()
                    .Where(x => x.GetProperty("caseId").GetString() == caseId)
                    .Select(x => (x.GetProperty("kind").GetString()!, x.GetProperty("serviceId").GetString(), x.GetProperty("priority").GetString()!))];
            async Task<JsonElement> Service(string actor, string id) =>
                (await Ok(actor, page)).GetProperty("services").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            static object Step(string id, string service, string step, string on, string? reference = null) =>
                new { id, serviceId = service, step, occurredOn = on, reference, note = (string?)null };

            await Forbidden(outsider, page);
            var shown = await Ok(reviewer, page);
            Check(shown.GetProperty("services").GetArrayLength() == 3 && !shown.GetProperty("records").GetBoolean(), $"The services are shown wrongly: {shown}");
            Check((await Attention()).Length == 0, "The queue has visit items before anything was recorded.");

            // EI-09: drafts for speech and OT. Only speech has a verified first visit, so only speech can be filed.
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, start, Step(NewId(), speech, "draft", Day()));
            foreach (var body in new[] { Step("short", speech, "draft", Day()), Step(NewId(), "DEMO-SVC", "draft", Day()), Step(NewId(), speech, "sent", Day()),
                Step(NewId(), speech, "draft", Day(1)), Step(NewId(), speech, "draft", Day(), "R-1"), Step(NewId(), speech, "filed", Day()) })
                await Invalid(coordinator, start, body);
            var draft = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, start, Step(draft, speech, "draft", Day(-1)));
            await host.ConflictAsync("start_status_reused", coordinator, start, Step(draft, speech, "draft", Day()));
            await host.ConflictAsync("start_status_recorded", coordinator, start, Step(NewId(), speech, "draft", Day()));
            await host.ConflictAsync("start_status_no_draft", coordinator, start, Step(NewId(), therapy, "filed", Day(), "R-OT"));
            await Ok(coordinator, start, Step(NewId(), therapy, "draft", Day()));
            await host.ConflictAsync("start_status_no_first_visit", coordinator, start, Step(NewId(), therapy, "filed", Day(), "R-OT"));
            var drafted = await Service(reviewer, speech);
            Check(drafted.GetProperty("startStatus").GetString() == "draft" && drafted.GetProperty("firstVisitOn").GetString() == Day(-7) &&
                (await Service(reviewer, therapy)).GetProperty("firstVisitOn").ValueKind == JsonValueKind.Null, $"A draft counts as filed: {drafted}");
            Check((await Attention()).SequenceEqual([("start_status_file", speech, "upcoming")]), $"The queue misses the filing: {string.Join(",", await Attention())}");
            await host.ConflictAsync("start_status_no_first_visit", coordinator, start, Step(NewId(), speech, "filed", Day(-8), "EIOD-RECEIPT-1"));
            await Ok(coordinator, start, Step(NewId(), speech, "filed", Day(), "EIOD-RECEIPT-1"));
            var filed = (await Ok(reviewer, page)).GetProperty("services").EnumerateArray().Count(x => x.GetProperty("startStatus").GetString() == "filed");
            Check(filed == 1 && (await Attention()).Length == 0, "Confirmed service starts are not 1.");

            // EI-07: leave that begins later is planned.
            object Leave(string id, string from, string? to = null) =>
                new { id, serviceId = instruction, provider = "Synthetic Instruction Agency", startsOn = from, endsOn = to, note = "The teacher is away" };
            await Invalid(coordinator, leave, Leave(NewId(), Day(12), Day(11)));
            var away = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, leave, Leave(away, Day(12)));
            await host.ConflictAsync("leave_reused", coordinator, leave, Leave(away, Day(13)));
            Check((await Service(reviewer, instruction)).GetProperty("leave")[0].GetProperty("status").GetString() == "planned", "Planned leave is shown as begun.");

            // EI-11: two missed visits, then the parent reports that the service resumed. Nothing is made up.
            object Missed(string id, string on) => new { id, serviceId = instruction, missedOn = on, reason = "No teacher during the gap" };
            await Invalid(coordinator, missed, Missed(NewId(), Day(1)));
            string first = NewId(), second = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, missed, Missed(first, Day(-10)));
            await Ok(coordinator, missed, Missed(second, Day(-6)));
            await host.ConflictAsync("missed_visit_reused", coordinator, missed, Missed(first, Day(-9)));
            await host.ConflictAsync("missed_visit_recorded", coordinator, missed, Missed(NewId(), Day(-6)));
            var resumed = new { id = NewId(), serviceId = instruction, resumedOn = Day(), reportedBy = "Parent, by phone", note = "The ride and the teacher are back" };
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, resumptions, resumed);
            await host.ConflictAsync("resumption_reused", coordinator, resumptions, resumed with { note = "Another note" });
            var instructed = await Service(reviewer, instruction);
            Check(instructed.GetProperty("missed").GetInt32() == 2 && instructed.GetProperty("madeUp").GetInt32() == 0 &&
                instructed.GetProperty("resumptions").GetArrayLength() == 1, $"Resuming made up visits: {instructed}");
            Check((await Attention()).SequenceEqual([("make_up_visit", instruction, "review")]), "The queue misses the visits to make up.");

            // A make-up visit is tied to one missed visit, after it and not in the future.
            string MakeUp(string id) => $"{missed}/{id}/make-up";
            await Forbidden(coordinator, MakeUp("M23-SVC-NONE"), new { heldOn = Day(), reference = "Attendance 7" });
            foreach (var body in new object[] { new { heldOn = Day(-10), reference = "Attendance 7" }, new { heldOn = Day(1), reference = "Attendance 7" },
                new { heldOn = Day(), reference = " " } })
                await Invalid(coordinator, MakeUp(first), body);
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, MakeUp(first), new { heldOn = Day(), reference = "Attendance 7" });
            await host.ConflictAsync("make_up_recorded", coordinator, MakeUp(first), new { heldOn = Day(), reference = "Attendance 8" });
            instructed = await Service(reviewer, instruction);
            Check(instructed.GetProperty("missed").GetInt32() == 2 && instructed.GetProperty("madeUp").GetInt32() == 1, "One make-up visit is not counted once.");
            Check((await Attention()).Length == 1, "The second missed visit left the queue.");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M23-VISITS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            var tables = new[] { "service_start_status", "provider_leave", "service_visit_missed", "service_visit_make_up", "service_resumption" };
            foreach (var table in tables)
                Check(SectionIds(exported, table).Length > 0 && SectionIds(exported, table).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {table}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, missed, Missed(NewId(), Day(-2)));
            Check((await Attention()).Length == 0 && (await Ok(coordinator, page)).GetProperty("services").GetArrayLength() == 3, "A closed case cannot be read.");

            foreach (var change in new[] { "UPDATE service_start_status SET note=note", "DELETE FROM service_visit_make_up",
                "TRUNCATE service_resumption", "DELETE FROM provider_leave", "UPDATE service_visit_missed SET reason=reason" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, $"""
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['{string.Join("','", tables)}']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_service_visits_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('{string.Join("','", tables)}'))
                        =(SELECT count(*) FROM service_start_status)+(SELECT count(*) FROM provider_leave)+(SELECT count(*) FROM service_visit_missed)
                        +(SELECT count(*) FROM service_visit_make_up)+(SELECT count(*) FROM service_resumption)
                """), "Unexpected visit privileges or audit history.");
            await Console.Out.WriteLineAsync("M23_SERVICE_VISITS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
