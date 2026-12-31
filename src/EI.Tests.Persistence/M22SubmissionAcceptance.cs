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
    // Submitted, returned, accepted and distributed are four events of one report version, and each version is
    // delivered to the parent on its own. A receipt for version 1 does not close the delivery of version 2 (EI-05).
    private static async Task VerifyM22SubmissionAsync(NpgsqlConnection admin, string password)
    {
        const string evaluator = "M22-SUB-EVAL", reviewer = "M22-SUB-REVIEW", coordinator = "M22-SUB-COORD", outsider = "M22-SUB-OUT",
            caseId = "M22-SUB-CASE";
        string packet = $"/api/workspace/cases/{caseId}/packet/documents", findings = $"/api/workspace/cases/{caseId}/findings",
            root = $"/api/workspace/cases/{caseId}/submission";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m22-submission-" + Guid.NewGuid().ToString("N"));
        const string checkedText = "Compared with the synthetic original";

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(evaluator, "evaluator"), (reviewer, "supervisor"), (coordinator, "coordinator"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    UPDATE person SET verified_identity=true WHERE id IN (SELECT person_id FROM user_account WHERE id='{{evaluator}}');
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','ei_number','{{caseId}}',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{evaluator}}','evaluator','evaluation'),('{{reviewer}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','audit_export'),('{{coordinator}}','coordinator','events'),
                        ('{{outsider}}','coordinator','events')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Bad(string path, object body, string message) => host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, path, body, message);
            async Task<string> File(string kind, string text, string? previousId = null, bool verify = true)
            {
                var id = Guid.NewGuid().ToString("N");
                var file = new ByteArrayContent([.. "%PDF-1.7\nM22 submission "u8, .. System.Text.Encoding.UTF8.GetBytes(text)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(evaluator, packet, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, previousId }, ApiJson)), "details" }, { file, "file", "document" }
                });
                if (verify)
                {
                    using (await host.RequestAsync(reviewer, $"{packet}/{id}/original")) { }
                    await Ok(reviewer, $"{packet}/{id}/reviews", new { decision = "verified", reason = checkedText });
                }
                return id;
            }
            async Task<JsonElement> Report(string actor, string id) => (await Ok(actor, root)).GetProperty("reports").EnumerateArray()
                .Single(x => x.GetProperty("documentId").GetString() == id);
            string events = root + "/events", delivery = root + "/delivery";
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            object Event(string document, string kind, string reference = "EIO-REF-1", string? note = null, string? on = null) =>
                new { documentId = document, @event = kind, occurredOn = on ?? today, reference, note };
            object Delivery(string document, string step, string? method = "mail", string? recipient = "Avery Example", string? on = null) =>
                new { documentId = document, step, occurredOn = on ?? today, method = step == "sent" ? method : null,
                    recipient = step == "sent" ? recipient : null, note = "Synthetic delivery of the report" };

            var authorizations = await Count(admin, "SELECT count(*) FROM \"authorization\"");
            Check((await host.SendAsync("", root)).Status == HttpStatusCode.Unauthorized, "The submission is public.");
            await Forbidden(outsider, root);

            // The team, then a report with the team's conclusion.
            var plan = await File("evaluation_team_plan", "team plan");
            await Ok(reviewer, findings + "/team", new
            {
                documentId = plan, disciplines = new[] { "speech" },
                members = new[] { new { accountId = evaluator, discipline = "speech", qualification = "Page 1" } }, finding = checkedText
            });
            var first = await File("mde_report", "report");
            await host.ConflictAsync("submission_report_not_ready", coordinator, events, Event(first, "submitted"));
            await Ok(reviewer, findings + "/conclusion", new
            { documentId = first, teamDocumentId = plan, outcome = "eligible", disposition = "verified", finding = "Synthetic conclusion of the team" });
            Check((await Report(coordinator, first)).GetProperty("next").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["submitted"]),
                "A ready report does not offer submission.");

            // Submitted, returned and accepted are separate. Whoever files the packet records them; a supervisor reads.
            await Forbidden(reviewer, events, Event(first, "submitted"));
            await Bad(events, Event(first, "sent"), "An unknown event was accepted.");
            await Bad(events, Event(first, "submitted", reference: ""), "A submission without a reference was accepted.");
            await Bad(events, Event(first, "submitted", on: DateTime.Today.AddDays(2).ToString("yyyy-MM-dd")), "A future date was accepted.");
            await host.ConflictAsync("submission_out_of_order", coordinator, events, Event(first, "accepted"));
            await host.ConflictAsync("submission_out_of_order", coordinator, delivery, Delivery(first, "received"));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, events, Event(first, "submitted"));
            await host.ConflictAsync("submission_event_recorded", coordinator, events, Event(first, "submitted", "EIO-REF-2"));
            await Bad(events, Event(first, "returned"), "A return without a reason was accepted.");
            await Ok(evaluator, events, Event(first, "returned", note: "The official asked for the signed summary"));
            await host.ConflictAsync("submission_out_of_order", coordinator, events, Event(first, "accepted"));
            Check((await Report(coordinator, first)).GetProperty("next").GetArrayLength() == 0, "A returned version can go on.");

            // The parent received version 1, before the correction.
            await Bad(delivery, Delivery(first, "sent", method: "pigeon"), "An unknown method was accepted.");
            await Bad(delivery, Delivery(first, "sent", recipient: " "), "A delivery to nobody was accepted.");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, delivery, Delivery(first, "sent"));
            await Ok(coordinator, delivery, Delivery(first, "received"));
            await host.ConflictAsync("delivery_recorded", coordinator, delivery, Delivery(first, "sent", "email"));

            // Version 2 goes the whole way. The receipt for version 1 does not close its delivery (EI-05).
            var second = await File("mde_report", "corrected report", first);
            await host.ConflictAsync("submission_report_not_ready", coordinator, events, Event(second, "submitted"));
            await Ok(reviewer, findings + "/conclusion", new
            { documentId = second, teamDocumentId = plan, outcome = "eligible", disposition = "verified", finding = "Synthetic conclusion of the team" });
            foreach (var step in new[] { "submitted", "accepted", "distributed" }) await Ok(coordinator, events, Event(second, step, "EIO-REF-3"));
            var view = await Ok(coordinator, root);
            Check(view.GetProperty("openDeliveries").GetInt32() == 1 && (await Report(coordinator, second)).GetProperty("deliveryOpen").GetBoolean() &&
                !(await Report(coordinator, first)).GetProperty("deliveryOpen").GetBoolean(), $"Version 2 is delivered by the receipt of version 1: {view}");
            await Ok(evaluator, delivery, Delivery(second, "sent", "email"));
            Check((await Report(coordinator, second)).GetProperty("deliveryOpen").GetBoolean(), "A sent report counts as received.");
            await Ok(coordinator, delivery, Delivery(second, "received"));
            Check((await Ok(reviewer, root)).GetProperty("openDeliveries").GetInt32() == 0, "The delivery stays open.");
            Check((await Report(reviewer, second)).GetProperty("events").GetArrayLength() == 3 && (await Report(reviewer, first)).GetProperty("events").GetArrayLength() == 2,
                "An event is missing.");
            Check(await Count(admin, "SELECT count(*) FROM \"authorization\"") == authorizations, "A submission opened an authorization.");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M22-SUBMISSION", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, table) in new[] { ("evaluation_submission_event", "evaluation_submission_event"), ("evaluation_report_delivery", "evaluation_report_delivery") })
                Check(SectionIds(records, section).Length > 0 && SectionIds(records, section).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {section}.");
            var third = await File("mde_report", "third report", second, verify: false);
            Check((await Report(coordinator, third)).GetProperty("status").GetString() == "waiting", "A waiting report is missing.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, delivery, Delivery(second, "sent"));

            foreach (var change in new[] { "UPDATE evaluation_submission_event SET note=note", "DELETE FROM evaluation_report_delivery", "TRUNCATE evaluation_submission_event" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['evaluation_submission_event','evaluation_report_delivery']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_submission_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('evaluation_submission_event','evaluation_report_delivery'))
                        =(SELECT count(*) FROM evaluation_submission_event)+(SELECT count(*) FROM evaluation_report_delivery)
                """), "Unexpected submission privileges or audit history.");
            await Console.Out.WriteLineAsync("M22_SUBMISSION_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
