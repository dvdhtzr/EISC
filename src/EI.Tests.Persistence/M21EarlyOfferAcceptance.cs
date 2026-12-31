using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Guide case EI-06: a therapist offers two weekly visits before the plan meeting. EISC keeps the offer
    // and shows no approved visits and no start. The approved plan does not turn it into a service either.
    private static async Task VerifyM21EarlyOfferAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M21-OFFER-COORD", other = "M21-OFFER-OTHER", reviewer = "M21-OFFER-REVIEW", outsider = "M21-OFFER-OUT",
            caseId = "M21-OFFER-CASE", child = "M21-OFFER-CHILD";
        const string plan = $"/api/workspace/cases/{caseId}/plan", offers = plan + "/offers";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m21-offer-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (outsider, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Offer','2024-03-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M21-OFFER-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string path, object body) =>
                Check((await host.SendAsync(coordinator, path, body)).Status == HttpStatusCode.BadRequest, "An invalid offer was accepted: " + body);
            static object Offer(string id, int visits = 2, string by = "Synthetic Speech Agency", string discipline = "speech", string on = "2026-10-05",
                int? minutes = 30, string? mode = "home", string? note = "Tuesday and Thursday mornings", string source = "Agency, by phone") =>
                new { id, offeredBy = by, discipline, weeklyVisits = visits, minutes, mode, offeredOn = on, source, note };
            static object End(string id, string reason = "withdrawn", string note = "The therapist has no time left") => new { id, reason, note };
            string Ends(string id) => $"{offers}/{id}/ends";
            async Task NothingApproved() => Check(await True(admin, $"""
                SELECT NOT EXISTS (SELECT 1 FROM service WHERE case_id='{caseId}') AND NOT EXISTS (SELECT 1 FROM task WHERE case_id='{caseId}')
                    AND NOT EXISTS (SELECT 1 FROM event WHERE case_id='{caseId}')
                """), "An offer created a service, a task or an event.");

            // The coordinator needs the access to plans. Without it, nothing is shown.
            var speech = NewId();
            await Forbidden(coordinator, offers, Offer(speech));
            Check((await Ok(coordinator, plan)).GetProperty("offers").GetArrayLength() == 0, "Offers are shown without access.");
            await Execute(admin, $"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','{coordinator}-plans','{caseId}','{coordinator}','coordinator','plans',now()-interval '1 day','{reviewer}','TEST',now())
                """);
            foreach (var actor in new[] { other, reviewer, outsider }) await Forbidden(actor, offers, Offer(speech));
            await Forbidden(outsider, plan);

            foreach (var body in new[]
            {
                Offer("short"), Offer(NewId(), 0), Offer(NewId(), 15), Offer(NewId(), by: " "), Offer(NewId(), discipline: "service_coordination"),
                Offer(NewId(), on: "2026-08-31"), Offer(NewId(), on: "2099-01-01"), Offer(NewId(), minutes: 0), Offer(NewId(), mode: "coordination"),
                Offer(NewId(), source: "x"), Offer(NewId(), note: new string('n', 501))
            }) await Invalid(offers, body);

            // The same save twice is one offer. Other content under the same id is refused.
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, offers, Offer(speech));
            await host.ConflictAsync("offer_save_reused", coordinator, offers, Offer(speech, 3));
            Check(await Count(admin, $"SELECT count(*) FROM early_offer WHERE case_id='{caseId}'") == 1, "The offer was not saved exactly once.");
            var therapy = NewId();
            await Ok(coordinator, offers, Offer(therapy, 1, "Synthetic Therapist", "occupational_therapy", minutes: null, mode: null, note: null));

            foreach (var actor in new[] { coordinator, reviewer })
            {
                var view = await Ok(actor, plan);
                var item = view.GetProperty("offers").EnumerateArray().Single(x => x.GetProperty("id").GetString() == speech);
                Check(!view.GetProperty("hasPlan").GetBoolean() && item.GetProperty("weeklyVisits").GetInt32() == 2 &&
                    item.GetProperty("enteredBy").GetString() == coordinator && item.GetProperty("ended").ValueKind == JsonValueKind.Null &&
                    item.GetProperty("canEnd").GetBoolean() == (actor == coordinator) && view.GetProperty("canOffer").GetBoolean() == (actor == coordinator),
                    "The offer is shown wrongly to " + actor);
            }
            await NothingApproved();

            // An offer that was taken back stays in the history.
            var end = NewId();
            foreach (var actor in new[] { other, reviewer }) await Forbidden(actor, Ends(therapy), End(end));
            await Forbidden(coordinator, Ends(NewId()), End(end));
            await Invalid(Ends(therapy), End(end, "lost"));
            await Invalid(Ends(therapy), End(end, note: "x"));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Ends(therapy), End(end));
            await host.ConflictAsync("offer_save_reused", coordinator, Ends(therapy), End(end, "mistake"));
            await host.ConflictAsync("offer_ended", coordinator, Ends(therapy), End(NewId()));
            await NothingApproved();

            // With a plan, the offer is history. The plan's own services are the only ones.
            await Execute(admin, $"""
                INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                VALUES ('AGY-A','M21-OFFER-BLOB','originals','{NewId()}{NewId()}',10,'application/pdf','TEST',now());
                INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
                VALUES ('AGY-A','M21-OFFER-PLAN','{caseId}',1,'2026-10-12T04:00:00Z','2026-10-12','M21-OFFER-BLOB','TEST',now());
                """);
            await host.ConflictAsync("offer_plan_exists", coordinator, offers, Offer(NewId()));
            await Ok(coordinator, offers, Offer(speech));
            var planned = await Ok(coordinator, plan);
            Check(planned.GetProperty("hasPlan").GetBoolean() && !planned.GetProperty("canOffer").GetBoolean() &&
                planned.GetProperty("offers").GetArrayLength() == 2 &&
                planned.GetProperty("offers").EnumerateArray().Single(x => x.GetProperty("id").GetString() == therapy)
                    .GetProperty("ended").GetProperty("reason").GetString() == "withdrawn", "The offers changed with the plan.");
            await NothingApproved();

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M21-OFFERS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "early_offer").Order().SequenceEqual(new[] { speech, therapy }.Order()) &&
                SectionIds(exported, "early_offer_end").Contains(end), "The export misses an offer.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, Ends(speech), End(NewId()));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain() AND bool_and(c.relrowsecurity AND c.relforcerowsecurity
                    AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE'))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_early\_offer%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                FROM pg_class c WHERE c.oid IN ('early_offer'::regclass,'early_offer_end'::regclass)
                """), "Unexpected privileges or audit history.");
            foreach (var table in new[] { "early_offer", "early_offer_end" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));

            Console.WriteLine("M21_OFFERS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, true);
        }
    }
}
