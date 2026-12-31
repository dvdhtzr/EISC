using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Test 2 of M23 (guide case EI-12): a supplemental evaluation gets its own authorization, entered from a verified
    // document and approved by another person. Its 30-day clock starts on that authorization's date and on nothing
    // else: the request, a prescription or a reported justification show no due date.
    private static async Task VerifyM23SupplementalAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M23-SUP-COORD", reviewer = "M23-SUP-REVIEW", second = "M23-SUP-SECOND", outsider = "M23-SUP-OUT",
            caseId = "M23-SUP-CASE", child = "M23-SUP-CHILD";
        const string root = $"/api/workspace/cases/{caseId}", changes = root + "/changes", requests = changes + "/requests", documents = root + "/documents";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m23-supplemental-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"), (outsider, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Rae Supplemental','2024-03-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M23-SUP-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{second}}','supervisor','documents_review')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M23-SUP-PLAN','{{caseId}}',1,'2026-10-12T04:00:00Z','2026-10-12','2027-10-11',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    VALUES ('AGY-A','M23-SUP-SPEECH','{{caseId}}','M23-SUP-PLAN',1,'speech','2x weekly',30,'home','home','accepted_no_first_visit','TEST',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid entry was accepted: " + JsonSerializer.Serialize(body));
            async Task<string> File(string kind, string label)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(label)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(coordinator, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId = (string?)null, receivedOn = Day() }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                await Open(reviewer, id);
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind, requestId = (string?)null, finding = "Compared with the original" });
                return id;
            }
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
            }
            static object Step(string step, string on, string reference) => new { step, occurredOn = on, reference, note = (string?)null, rightsFollowUp = (string?)null };
            static object Event(string id, string kind, string on, string detail) => new { id, kind, occurredOn = on, detail };
            static object Authorization(string id, string document, string on, string number = "SUPP-OT-1") => new { id, documentId = document, number, authorizedOn = on };
            static object Review(string id, string decision = "approved", string finding = "The letter authorizes the OT evaluation") => new { id, decision, finding };
            async Task<JsonElement> Supplemental(string actor, string id) => (await Ok(actor, changes)).GetProperty("requests").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id).GetProperty("supplemental");
            async Task<(string Kind, string Priority, string? Due)[]> Attention() =>
                [.. (await Ok(coordinator, "/api/workspace/queue")).GetProperty("attention").EnumerateArray()
                    .Where(x => x.GetProperty("caseId").GetString() == caseId)
                    .Select(x => (x.GetProperty("kind").GetString()!, x.GetProperty("priority").GetString()!, x.GetProperty("dueOn").GetString()))];

            // The request, the prescription and the reported justification start no clock (EI-12).
            var request = NewId();
            await Ok(coordinator, requests, new { id = request, serviceId = (string?)null, kind = "supplemental_evaluation", discipline = "occupational_therapy",
                askedBy = "Pediatrician, by prescription", askedOn = Day(-20), reason = "Concern about fine motor skills", currentDelivery = "Speech only",
                requested = "A supplemental occupational therapy evaluation", weeklyVisits = (int?)null, familyPriority = "Help with feeding and grasping",
                wantedFrom = Day(-20) });
            await Ok(coordinator, $"{requests}/{request}/steps", Step("submitted", Day(-19), "EIOD-SUP-1"));
            await File("prescription", "Synthetic OT prescription");
            string events = $"{requests}/{request}/supplemental/events", authorization = $"{requests}/{request}/supplemental/authorization",
                review = authorization + "/review";
            var justification = NewId();
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, events, Event(justification, "justification", Day(-2), "Now in EI-Hub"));
            foreach (var body in new[] { Event("short", "justification", Day(-2), "Now in EI-Hub"), Event(justification, "visit", Day(-2), "Now in EI-Hub"),
                Event(justification, "justification", Day(1), "Now in EI-Hub"), Event(justification, "justification", Day(-21), "Now in EI-Hub"),
                Event(justification, "justification", Day(-2), " ") })
                await Invalid(coordinator, events, body);
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, events, Event(justification, "justification", Day(-2), "The service lead says it is in EI-Hub"));
            await host.ConflictAsync("supplemental_event_reused", coordinator, events, Event(justification, "justification", Day(-1), "In EI-Hub"));
            await host.ConflictAsync("supplemental_event_recorded", coordinator, events, Event(NewId(), "justification", Day(-1), "In EI-Hub"));
            await host.ConflictAsync("supplemental_not_authorized", coordinator, events, Event(NewId(), "appointment", Day(3), "Synthetic OT Agency"));
            var shown = await Supplemental(reviewer, request);
            Check(shown.GetProperty("justificationReported").GetBoolean() && shown.GetProperty("authorizedOn").ValueKind == JsonValueKind.Null &&
                !shown.GetProperty("clockStarted").GetBoolean() && shown.GetProperty("dueOn").ValueKind == JsonValueKind.Null &&
                shown.GetProperty("appointmentOn").ValueKind == JsonValueKind.Null, $"EI-12 is shown wrongly: {shown}");
            Check(!(await Attention()).Any(x => x.Kind.StartsWith("supplemental", StringComparison.Ordinal)), "The queue has a due date without an authorization.");

            // Its own authorization, from a verified document. Until another supervisor approves it, there is still no due date.
            var letter = await File("authorization", "Synthetic OT evaluation authorization");
            var entry = NewId();
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, authorization, Authorization(entry, letter, Day(-5)));
            foreach (var body in new[] { Authorization("short", letter, Day(-5)), Authorization(entry, letter, Day(1)), Authorization(entry, letter, Day(-21)),
                Authorization(entry, letter, Day(-5), " ") })
                await Invalid(coordinator, authorization, body);
            var plan = await File("family_plan", "Synthetic plan, not a letter");
            await Invalid(coordinator, authorization, Authorization(entry, plan, Day(-5)));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, authorization, Authorization(entry, letter, Day(-5)));
            await host.ConflictAsync("supplemental_authorization_reused", coordinator, authorization, Authorization(entry, letter, Day(-4)));
            await host.ConflictAsync("supplemental_authorization_open", coordinator, authorization, Authorization(NewId(), letter, Day(-4)));
            shown = await Supplemental(coordinator, request);
            Check(shown.GetProperty("authorization").GetProperty("status").GetString() == "pending" && shown.GetProperty("dueOn").ValueKind == JsonValueKind.Null &&
                !shown.GetProperty("authorization").GetProperty("canReview").GetBoolean(), $"A pending authorization starts the clock: {shown}");
            Check((await Ok(reviewer, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray()
                .Single(x => x.GetProperty("caseId").GetString() == caseId).GetProperty("changes").GetInt32() == 1, "The supervisor's queue misses the authorization.");

            // A rejection lets the coordinator enter it again; an approval starts the 30 days from the authorization date.
            await Forbidden(coordinator, review, Review(NewId()));
            await host.ConflictAsync("change_documents_not_opened", second, review, Review(NewId()));
            await Open(second, letter);
            await Ok(second, review, Review(NewId(), "rejected", "The number on the letter differs"));
            Check((await Supplemental(coordinator, request)).GetProperty("dueOn").ValueKind == JsonValueKind.Null, "A rejected authorization starts the clock.");
            var again = NewId();
            await Ok(coordinator, authorization, Authorization(again, letter, Day(-5), "SUPP-OT-2"));
            var decision = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(second, review, Review(decision));
            await host.ConflictAsync("change_review_reused", second, review, Review(decision, "rejected"));
            await host.ConflictAsync("change_reviewed", reviewer, review, Review(NewId()));
            shown = await Supplemental(coordinator, request);
            Check(shown.GetProperty("clockStarted").GetBoolean() && shown.GetProperty("authorizedOn").GetString() == Day(-5) &&
                shown.GetProperty("dueOn").GetString() == Day(25), $"The clock did not start from the authorization: {shown}");
            Check((await Attention()).Contains(("supplemental_evaluation_due", "upcoming", Day(25))), "The queue misses the evaluation due date.");
            Check(!(await Attention()).Any(x => x.Kind.StartsWith("plan_change_", StringComparison.Ordinal)), "The queue asks for an official plan change.");

            // Appointment and completion. The appointment is not before the authorization; completion is not in the future.
            await Invalid(coordinator, events, Event(NewId(), "appointment", Day(-6), "Synthetic OT Agency"));
            await Ok(coordinator, events, Event(NewId(), "appointment", Day(-1), "Synthetic OT Agency, at home"));
            await Invalid(coordinator, events, Event(NewId(), "completed", Day(1), "Report expected next week"));
            await Ok(coordinator, events, Event(NewId(), "completed", Day(), "Evaluation done, report expected next week"));
            shown = await Supplemental(reviewer, request);
            Check(shown.GetProperty("status").GetString() == "completed" && shown.GetProperty("appointmentOn").GetString() == Day(-1), $"Completion is shown wrongly: {shown}");
            Check(!(await Attention()).Any(x => x.Kind.StartsWith("supplemental", StringComparison.Ordinal)), "A completed evaluation stays in the queue.");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M23-SUPPLEMENTAL", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            var tables = new[] { "supplemental_evaluation_event", "supplemental_authorization", "supplemental_authorization_review" };
            foreach (var table in tables)
                Check(SectionIds(exported, table).Length > 0 && SectionIds(exported, table).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {table}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, events, Event(NewId(), "appointment", Day(), "Another visit"));

            foreach (var change in new[] { "UPDATE supplemental_evaluation_event SET detail=detail", "DELETE FROM supplemental_authorization",
                "TRUNCATE supplemental_authorization_review" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, $"""
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['{string.Join("','", tables)}']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_supplemental_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('supplemental_evaluation_event','supplemental_authorization','supplemental_authorization_review'))
                        =(SELECT count(*) FROM supplemental_evaluation_event)+(SELECT count(*) FROM supplemental_authorization)
                        +(SELECT count(*) FROM supplemental_authorization_review)
                """), "Unexpected supplemental privileges or audit history.");
            await Console.Out.WriteLineAsync("M23_SUPPLEMENTAL_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
