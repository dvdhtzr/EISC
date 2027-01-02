using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M27 part 1. A parent's inspection request shows its due date: 10 days after receipt, before any meeting, and
    // five working days when mediation or a hearing was asked for. It closes only when a supervisor with the audit
    // export records its delivery through a reviewer export made for parent inspection. Disputes are kept as received.
    // Every value is invented.
    private static async Task VerifyM27InspectionRequestsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M27-IR-COORD", reviewer = "M27-IR-REVIEW", stranger = "M27-IR-STRANGER", biller = "M27-IR-BILLER",
            caseId = "M27-IR-CASE", child = "M27-IR-CHILD";
        const string page = $"/api/workspace/cases/{caseId}/inspections", queue = "/api/workspace/inspections";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m27-inspection-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        static DateOnly WorkingDaysAfter(DateOnly day, int days)
        {
            while (days > 0)
            {
                day = day.AddDays(1);
                if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days--;
            }
            return day;
        }

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (stranger, "supervisor"), (biller, "biller")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Rowan Inspected','2024-07-08','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M27-IR-100',
                        'referral_date','{{Day(-100)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{biller}}','biller','billing')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, object body) =>
                Check((await host.SendAsync(actor, page, body)).Status == HttpStatusCode.BadRequest, "An invalid record was accepted: " + JsonSerializer.Serialize(body));
            object Request(string id, string receivedOn, string? meetingOn = null, bool hearing = false, string scope = "The whole record") => new
            {
                kind = "request", id, receivedOn, requestedBy = "Parent of the child", scope, meetingOn, hearingRequest = hearing
            };
            object Delivery(string id, string requestId, string exportId, string? deliveredOn = null, string? redactions = null) => new
            {
                kind = "delivery", id, requestId, exportId, deliveredOn = deliveredOn ?? Day(0), method = "in_person", redactions
            };
            async Task<JsonElement> Item(string actor, string id) => (await Ok(actor, page)).GetProperty("requests").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id);

            // The due date follows the earliest limit.
            var plain = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, page, Request(plain, Day(-3)));
            var item = await Item(coordinator, plain);
            Check(item.GetProperty("dueOn").GetString() == Day(7) && item.GetProperty("status").GetString() == "open",
                $"The 10-day limit is wrong: {item}");
            await host.ConflictAsync("inspection_reused", coordinator, page, Request(plain, Day(-3), scope: "Only the plan"));
            var meeting = NewId();
            await Ok(reviewer, page, Request(meeting, Day(-1), Day(2)));
            Check((await Item(reviewer, meeting)).GetProperty("dueOn").GetString() == Day(1), "The meeting does not bring the due date forward.");
            var hearing = NewId();
            await Ok(coordinator, page, Request(hearing, Day(-20), hearing: true));
            item = await Item(coordinator, hearing);
            Check(item.GetProperty("dueOn").GetString() == WorkingDaysAfter(today.AddDays(-20), 5).ToString("yyyy-MM-dd")
                && item.GetProperty("status").GetString() == "overdue", $"The five-working-day rule is wrong: {item}");

            await Invalid(coordinator, Request(NewId(), Day(1)));
            await Invalid(coordinator, Request(NewId(), Day(-1), Day(-1)));
            await Invalid(coordinator, new { kind = "request", id = NewId(), receivedOn = Day(0), requestedBy = "P", scope = "All", meetingOn = (string?)null, hearingRequest = false });
            await Invalid(coordinator, new { kind = "refund", id = NewId() });
            await Forbidden(stranger, page);
            await Forbidden(biller, page);
            await Forbidden(stranger, page, Request(NewId(), Day(0)));

            // The queue lists the requests not delivered, soonest due first.
            var queued = (await Ok(reviewer, queue)).GetProperty("requests").EnumerateArray()
                .Where(x => x.GetProperty("caseId").GetString() == caseId).Select(x => x.GetProperty("id").GetString()).ToArray();
            Check(queued.SequenceEqual([hearing, meeting, plain]), "The queue is not in due order.");
            Check(!(await Ok(stranger, queue)).GetProperty("requests").EnumerateArray().Any(x => x.GetProperty("caseId").GetString() == caseId),
                "A supervisor without the case saw its requests.");
            await Forbidden(biller, queue);

            // A delivery needs a reviewer export made for parent inspection, and a supervisor with the audit export.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var review = await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-IR-REVIEW", "internal_review", "Synthetic lead"), CancellationToken.None);
            var copy = await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-IR-COPY", "parent_inspection", "Parent of the child"), CancellationToken.None);
            Check((await Ok(reviewer, page)).GetProperty("exports").EnumerateArray().Select(x => x.GetProperty("id").GetString())
                .SequenceEqual([copy.ExportId]), "The parent inspection exports are not offered.");
            await Forbidden(coordinator, page, Delivery(NewId(), plain, copy.ExportId));
            await host.ConflictAsync("inspection_export_required", reviewer, page, Delivery(NewId(), plain, review.ExportId));
            await Invalid(reviewer, Delivery(NewId(), plain, copy.ExportId, Day(1)));
            await Invalid(reviewer, Delivery(NewId(), NewId(), copy.ExportId));
            var delivery = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await Ok(reviewer, page, Delivery(delivery, plain, copy.ExportId, redactions: "Another child's name in a shared note"));
            await host.ConflictAsync("inspection_reused", reviewer, page, Delivery(delivery, plain, copy.ExportId));
            await host.ConflictAsync("inspection_delivered", reviewer, page, Delivery(NewId(), plain, copy.ExportId));
            item = await Item(coordinator, plain);
            Check(item.GetProperty("status").GetString() == "delivered" && !item.GetProperty("delivery").GetProperty("late").GetBoolean()
                && item.GetProperty("delivery").GetProperty("redactions").GetString() == "Another child's name in a shared note",
                $"The delivery is wrong: {item}");
            Check(!(await Ok(coordinator, queue)).GetProperty("requests").EnumerateArray().Any(x => x.GetProperty("id").GetString() == plain),
                "A delivered request stays in the queue.");

            // A dispute, kept as received.
            await Invalid(coordinator, new { kind = "dispute", id = NewId(), requestId = plain, receivedOn = Day(-4), note = "Too early" });
            var dispute = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await Ok(coordinator, page, new { kind = "dispute", id = dispute, requestId = plain, receivedOn = Day(0), note = "The parent says a page is missing" });
            Check((await Item(reviewer, plain)).GetProperty("disputes").GetArrayLength() == 1, "The dispute is not shown.");

            // A closed case keeps taking requests.
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await Ok(reviewer, page, Request(NewId(), Day(0)));

            // The reviewer export holds every record.
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-IR-EXPORT", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, count) in new[] { ("inspection_request", 4), ("inspection_delivery", 1), ("inspection_dispute", 1) })
                Check(SectionIds(exported, section).Length == count, $"The export does not hold every {section}.");

            foreach (var table in new[] { "inspection_request", "inspection_delivery", "inspection_dispute" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            await Execute(admin, "SELECT set_config('eisc.m27_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m27_saved_agency'),false)");
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','inspection_request','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','inspection_delivery','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','inspection_dispute','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_inspection_record(text,text,jsonb)','EXECUTE')
                    AND has_function_privilege('eisc_runtime','eisc_inspection_queue(text)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_inspection_record(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_inspection_view(text,text,text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('inspection_request','inspection_delivery','inspection_dispute')) =
                    (SELECT count(*) FROM inspection_request)+(SELECT count(*) FROM inspection_delivery)+(SELECT count(*) FROM inspection_dispute)
                """), "The audit history does not match the inspection records.");
            Console.WriteLine("M27_INSPECTION_REQUESTS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
