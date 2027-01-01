using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M26 part 2. The coordinator records a delivered visit from the provider's session note, with its provider, start,
    // minutes and delivery, and adds the caregiver log later. A parent's report is kept as the parent's, with no note.
    // A note backs one visit, visits of a service do not overlap, and a visit recorded by mistake is withdrawn, not
    // removed. Providers are recorded by an administrator under Who can bill. Every record is in the reviewer export.
    private static async Task VerifyM26DeliveredVisitsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M26-DV-COORD", reviewer = "M26-DV-REVIEW", outsider = "M26-DV-OUT", manager = "M26-DV-ADMIN",
            caseId = "M26-DV-CASE", child = "M26-DV-CHILD", speech = "M26-DV-SPEECH";
        const string page = $"/api/workspace/cases/{caseId}/service-visits", delivered = page + "/delivered",
            documents = $"/api/workspace/cases/{caseId}/documents", authority = "/api/workspace/billing-authority";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m26-visits-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        static string At(int hour) => $"{hour:00}:00";

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator"), (manager, "admin")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Rae Delivered','2024-05-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M26-DV-100',
                        'referral_date','{{Day(-120)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{outsider}}','coordinator','events'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M26-DV-PLAN','{{caseId}}',1,now()-interval '60 days','{{Day(-60)}}','{{Day(300)}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,
                        created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M26-DV-PLAN',1,'speech','1x weekly',30,'home','home','accepted_no_first_visit','TEST',now());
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
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId = (string?)null, receivedOn = Day(-1) }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                return id;
            }
            async Task Verify(string id, string kind)
            {
                using (var response = await host.RequestAsync(reviewer, $"{documents}/{id}/original"))
                    Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind, requestId = (string?)null, finding = "Compared with the original" });
            }
            async Task<JsonElement> Service(string actor) =>
                (await Ok(actor, page)).GetProperty("services").EnumerateArray().Single(x => x.GetProperty("id").GetString() == speech);
            object Provider(string id, string discipline, string number) => new
            {
                id, kind = "provider", name = "Synthetic Therapist " + number, providerNumber = number, discipline, route = (string?)null,
                accountId = (string?)null, endsId = (string?)null, startsOn = Day(-200), endsOn = (string?)null,
                reference = "Synthetic provider roster", basis = "invented", note = (string?)null
            };

            // An administrator records the providers. A provider needs a discipline and a number of its own.
            string therapist = NewId(), physical = NewId();
            await Forbidden(coordinator, authority, Provider(NewId(), "speech", "SLP-1"));
            await Invalid(manager, authority, Provider(NewId(), "service_coordination", "SLP-1"));
            await Invalid(manager, authority, Provider(NewId(), "speech", "x"));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(manager, authority, Provider(therapist, "speech", "SLP-1"));
            await host.ConflictAsync("provider_number_overlaps", manager, authority, Provider(NewId(), "speech", "SLP-1"));
            await Ok(manager, authority, Provider(physical, "physical_therapy", "PT-1"));
            var providers = (await Ok(coordinator, page)).GetProperty("providers");
            Check(providers.GetArrayLength() >= 2 && providers.EnumerateArray().Any(p => p.GetProperty("id").GetString() == therapist &&
                p.GetProperty("discipline").GetString() == "speech"), $"The providers are not offered: {providers}");

            // A visit from the provider's session note.
            var note = await File("session_note", "Synthetic session note, speech");
            object Visit(string id, string provider, string start, int minutes, string document, string mode = "home", int day = -3) => new
            {
                id, serviceId = speech, source = "session_note", visitedOn = Day(day), providerId = provider, startTime = start, minutes, mode,
                sessionNoteId = document, progress = "Used two-word phrases at snack time", reportedBy = (string?)null, note = (string?)null
            };
            var visit = NewId();
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, delivered, Visit(NewId(), therapist, At(10), 30, note));
            foreach (var body in new[]
            {
                Visit("short", therapist, At(10), 30, note), Visit(NewId(), therapist, "25:00", 30, note),
                Visit(NewId(), therapist, At(10), 0, note), Visit(NewId(), therapist, At(10), 30, note, "moon"),
                Visit(NewId(), therapist, At(10), 30, note, day: 1), Visit(NewId(), NewId(), At(10), 30, note),
                Visit(NewId(), therapist, At(10), 30, NewId())
            })
                await Invalid(coordinator, delivered, body);
            await host.ConflictAsync("visit_provider_discipline", coordinator, delivered, Visit(NewId(), physical, At(10), 30, note));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, delivered, Visit(visit, therapist, At(10), 30, note));
            await host.ConflictAsync("delivered_visit_reused", coordinator, delivered, Visit(visit, therapist, At(10), 25, note));
            await host.ConflictAsync("session_note_used", coordinator, delivered, Visit(NewId(), therapist, At(14), 30, note));
            var later = await File("session_note", "Synthetic session note, overlapping");
            await host.ConflictAsync("delivered_visit_overlaps", coordinator, delivered, Visit(NewId(), therapist, At(10), 30, later));
            var shown = (await Service(reviewer)).GetProperty("delivered").EnumerateArray().Single();
            Check(shown.GetProperty("source").GetString() == "session_note" && shown.GetProperty("minutes").GetInt32() == 30 &&
                shown.GetProperty("sessionNote").GetProperty("status").GetString() == "waiting" &&
                shown.GetProperty("caregiverLog").ValueKind == JsonValueKind.Null, $"The visit is shown wrongly: {shown}");
            await Verify(note, "session_note");
            shown = (await Service(reviewer)).GetProperty("delivered").EnumerateArray().Single();
            Check(shown.GetProperty("sessionNote").GetProperty("verifiedAs").GetString() == "session_note", "The verified note is not shown.");

            // The caregiver log arrives later. One log for a visit, and a document backs one visit.
            var log = await File("caregiver_log", "Synthetic caregiver log");
            string Log(string id) => $"{delivered}/{id}/caregiver-log";
            await Forbidden(coordinator, Log(NewId()), new { documentId = log });
            await Invalid(coordinator, Log(visit), new { documentId = NewId() });
            await host.ConflictAsync("caregiver_log_used", coordinator, Log(visit), new { documentId = note });
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Log(visit), new { documentId = log });
            await host.ConflictAsync("caregiver_log_recorded", coordinator, Log(visit), new { documentId = later });

            // A parent's report is the parent's, with no note or provider.
            object Parent(string id) => new
            {
                id, serviceId = speech, source = "parent", visitedOn = Day(-1), providerId = (string?)null, startTime = (string?)null,
                minutes = (int?)null, mode = (string?)null, sessionNoteId = (string?)null, progress = (string?)null,
                reportedBy = "Parent, by phone", note = "The therapist came on Tuesday"
            };
            await Invalid(coordinator, delivered, new
            {
                id = NewId(), serviceId = speech, source = "parent", visitedOn = Day(-1), providerId = therapist, startTime = At(9), minutes = 30,
                mode = "home", sessionNoteId = later, progress = (string?)null, reportedBy = "Parent, by phone", note = "The therapist came"
            });
            var reported = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, delivered, Parent(reported));
            var parent = (await Service(reviewer)).GetProperty("delivered").EnumerateArray().Single(x => x.GetProperty("id").GetString() == reported);
            Check(parent.GetProperty("source").GetString() == "parent" && parent.GetProperty("sessionNote").ValueKind == JsonValueKind.Null,
                $"The parent's report looks like a provider's visit: {parent}");

            // A visit recorded by mistake is withdrawn and kept.
            var mistaken = NewId();
            await Ok(coordinator, delivered, Visit(mistaken, therapist, At(9), 30, later, day: -2));
            string Withdrawal(string id) => $"{delivered}/{id}/withdrawal";
            await Invalid(coordinator, Withdrawal(mistaken), new { reason = "short" });
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Withdrawal(mistaken), new { reason = "Entered on the wrong child" });
            await host.ConflictAsync("delivered_visit_voided", coordinator, Withdrawal(mistaken), new { reason = "Another reason for it" });
            var spare = await File("caregiver_log", "Synthetic spare log");
            await host.ConflictAsync("delivered_visit_voided", coordinator, Log(mistaken), new { documentId = spare });
            var withdrawn = (await Service(reviewer)).GetProperty("delivered").EnumerateArray().Single(x => x.GetProperty("id").GetString() == mistaken);
            Check(withdrawn.GetProperty("void").GetProperty("reason").GetString() == "Entered on the wrong child", "The withdrawal is not shown.");
            Check((await Ok(reviewer, page)).GetProperty("documents").EnumerateArray().Count() == 4, "The documents of the case are not offered.");

            // The reviewer export holds every record and the provider of each visit.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M26-VISITS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var table in new[] { "service_visit_delivery", "service_visit_caregiver_log", "service_visit_delivery_void" })
                Check(SectionIds(exported, table).Length > 0 && SectionIds(exported, table).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {table}.");
            Check(SectionIds(exported, "billing_authority").Contains(therapist) && !SectionIds(exported, "billing_authority").Contains(physical),
                "The export does not hold the provider of the visits alone.");

            // A closed case can be read and not changed. The web login reaches the checked functions only.
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, delivered, Parent(NewId()));
            foreach (var change in new[] { "UPDATE service_visit_delivery SET note=note", "DELETE FROM service_visit_caregiver_log",
                "TRUNCATE service_visit_delivery_void" })
                await Reject<PostgresException>(() => Execute(admin, change));
            // The chain is checked for this agency, whatever an earlier check left on the connection.
            await Execute(admin, "SELECT set_config('eisc.m26_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m26_saved_agency'),false)");
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','service_visit_delivery','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','service_visit_caregiver_log','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','service_visit_delivery_void','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_service_visits_'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('service_visit_delivered','service_visit_caregiver_log','service_visit_withdrawn'))
                    = (SELECT count(*) FROM service_visit_delivery)+(SELECT count(*) FROM service_visit_caregiver_log)
                        +(SELECT count(*) FROM service_visit_delivery_void)
                """), "The audit history does not match the visits.");
            Console.WriteLine("M26_DELIVERED_VISITS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
