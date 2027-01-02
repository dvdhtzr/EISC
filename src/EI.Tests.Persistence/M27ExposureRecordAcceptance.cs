using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M27 part 4. A supervisor opens an exposure for a case or one of its exports. The named accounts lose the case at
    // once and the export cannot be opened while the exposure is open. EISC lists who acted on it, tracks the report
    // deadline (seven days, or the approved value) and keeps every notification and its receipt. Every value is invented.
    private static async Task VerifyM27ExposureRecordAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M27-EX-COORD", reviewer = "M27-EX-REVIEW", exposed = "M27-EX-LEAK", approver = "M27-EX-APPROVE",
            biller = "M27-EX-BILLER", caseId = "M27-EX-CASE", elsewhere = "M27-EX-ELSE";
        const string exposures = "/api/workspace/exposures";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m27-exposure-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (exposed, "supervisor"), (approver, "supervisor"), (biller, "biller")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    SELECT 'AGY-A',x.id||'-CHILD','child',true,x.name,'2025-03-04','TEST',now()
                    FROM (VALUES ('{{caseId}}','Esme Exposed'),('{{elsewhere}}','Elio Else')) x(id,name);
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',x.id,'child_id',x.id||'-CHILD','ei_number',x.ei,
                        'referral_date','{{Day(-60)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{caseId}}','M27-EX-100'),('{{elsewhere}}','M27-EX-101')) x(id,ei) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||c||'-'||scope,c,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{exposed}}','supervisor','audit_export'),('{{biller}}','biller','billing')) a(account,role,scope)
                    CROSS JOIN (VALUES ('{{caseId}}'),('{{elsewhere}}')) k(c);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Invalid(string actor, object body) =>
                host.ExpectAsync(HttpStatusCode.BadRequest, actor, exposures, body, "An invalid exposure was accepted: " + JsonSerializer.Serialize(body));
            var records = $"/api/workspace/cases/{caseId}/records";

            // Work on the case that the viewers list must show: a request by the coordinator, and an export the second
            // supervisor opens.
            await Ok(coordinator, $"/api/workspace/cases/{caseId}/inspections", new
            {
                kind = "request", id = NewId(), receivedOn = Day(-1), requestedBy = "Parent of the child", scope = "All records",
                meetingOn = (string?)null, hearingRequest = false
            });
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var export = (await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-EX-EXPORT", "internal_review", "Synthetic lead"), CancellationToken.None)).ExportId;
            var other = (await exports.WriteAsync(new(Agency, reviewer, elsewhere, "M27-EX-EXPORT-ELSE", "internal_review", "Synthetic lead"), CancellationToken.None)).ExportId;
            await exports.OpenAsync(Agency, exposed, caseId, export, CancellationToken.None);
            await Ok(exposed, records);

            object Open(string id, string[] accounts, string? exportId = null, string discovered = "", string description = "A badge was left signed in") => new
            {
                kind = "open", id, caseId, exportId, discoveredOn = discovered == "" ? Day(-10) : discovered, description, accounts
            };
            await Forbidden(coordinator, exposures, Open(NewId(), [exposed]));
            await Forbidden(biller, exposures, Open(NewId(), [exposed]));
            await Forbidden(coordinator, exposures);
            await Invalid(reviewer, Open(NewId(), [reviewer]));
            await Invalid(reviewer, Open(NewId(), ["M27-EX-NOBODY"]));
            await Invalid(reviewer, Open(NewId(), []));
            await Invalid(reviewer, Open(NewId(), [], other));
            await Invalid(reviewer, Open(NewId(), [exposed], discovered: Day(1)));

            // A case exposure: the named account loses the case at once.
            var first = NewId();
            JsonElement item = default;
            for (var attempt = 0; attempt < 2; attempt++) item = await Ok(reviewer, exposures, Open(first, [exposed]));
            await host.ConflictAsync("exposure_reused", reviewer, exposures, Open(first, [exposed], description: "Another account"));
            await Forbidden(exposed, records);
            await Reject<UnauthorizedAccessException>(() => exports.OpenAsync(Agency, exposed, caseId, export, CancellationToken.None));
            await Ok(exposed, $"/api/workspace/cases/{elsewhere}/records");
            var viewers = item.GetProperty("viewers").EnumerateArray().ToDictionary(x => x.GetProperty("accountId").GetString()!);
            Check(item.GetProperty("status").GetString() == "overdue" && item.GetProperty("reportDueOn").GetString() == Day(-3)
                && item.GetProperty("reportingDays").GetInt32() == 7 && item.GetProperty("daysLeft").GetInt32() == -3
                && item.GetProperty("stopped").GetArrayLength() == 1
                && item.GetProperty("stopped")[0].GetProperty("accountId").GetString() == exposed
                && viewers.ContainsKey(coordinator) && viewers.ContainsKey(exposed) && viewers.ContainsKey(reviewer)
                && viewers[exposed].GetProperty("actions").EnumerateArray().Any(x => x.GetString() == "audit_export_opened"),
                $"The case exposure is wrong: {item}");

            // An approved value shortens the deadline of exposures discovered from then on.
            const string policies = "/api/workspace/policy-values";
            var policy = NewId();
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, policies + "/proposals", new
            {
                id = NewId(), ruleId = "M27-EXPOSURE-BAD", activity = "exposure_reporting", source = "Synthetic incident rule",
                section = "Exposure", effectiveFrom = Day(-1), effectiveTo = (string?)null, basis = "invented", value = new { reporting_days = 0 }
            }, "A deadline of no days was proposed");
            await Ok(reviewer, policies + "/proposals", new
            {
                id = policy, ruleId = "M27-EXPOSURE", activity = "exposure_reporting", source = "Synthetic incident rule",
                section = "Exposure", effectiveFrom = Day(-1), effectiveTo = (string?)null, basis = "invented", value = new { reporting_days = 5 }
            });
            await Ok(approver, $"{policies}/proposals/{policy}/decision", new { decision = "approved", reason = "Checked against the synthetic rule" });

            // An export exposure: nobody opens the export while it is open.
            var second = NewId();
            item = await Ok(reviewer, exposures, Open(second, [], export, Day(0), "The export was sent to the wrong address"));
            Check(item.GetProperty("reportDueOn").GetString() == Day(5) && item.GetProperty("policyId").GetString() == "M27-EXPOSURE"
                && item.GetProperty("status").GetString() == "open" && item.GetProperty("stopped").GetArrayLength() == 0
                && item.GetProperty("viewers").EnumerateArray().Any(x => x.GetProperty("accountId").GetString() == exposed),
                $"The export exposure is wrong: {item}");
            var blocked = "";
            try { await exports.OpenAsync(Agency, reviewer, caseId, export, CancellationToken.None); }
            catch (OperationConflictException e) { blocked = e.Code; }
            Check(blocked == "export_exposed", "The exposed export was opened.");
            await host.ConflictAsync("export_exposed", reviewer, $"/api/workspace/cases/{caseId}/exports/{export}/files/manifest", null);

            // Notifications and receipts. Closing needs the report.
            object Notify(string id, string exposure, string type, string sentOn, string recipient = "Parent of the child") => new
            {
                kind = "notification", id, exposureId = exposure, type, recipient, method = "mail", sentOn, summary = "What was exposed and what was done"
            };
            object Close(string id, string exposure) => new { kind = "close", id, exposureId = exposure, closedOn = Day(0), reason = "Access stopped and reported" };
            var notice = NewId();
            await Ok(reviewer, exposures, Notify(notice, first, "notice", Day(-2)));
            await Invalid(reviewer, Notify(NewId(), first, "notice", Day(-11)));
            await Invalid(reviewer, Notify(NewId(), first, "rumour", Day(-2)));
            await host.ConflictAsync("exposure_unreported", reviewer, exposures, Close(NewId(), first));
            var report = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                item = await Ok(reviewer, exposures, Notify(report, first, "report", Day(-1), "Synthetic bureau of early intervention"));
            Check(item.GetProperty("status").GetString() == "reported_late" && item.GetProperty("reportedOn").GetString() == Day(-1),
                $"A late report is not marked: {item}");
            object Receipt(string id, string notification, string evidence = "Signed return card 0001") => new
            {
                kind = "receipt", id, notificationId = notification, receivedOn = Day(0), evidence
            };
            var receipt = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, exposures, Receipt(receipt, report));
            await host.ConflictAsync("exposure_reused", reviewer, exposures, Receipt(receipt, report, "Another card"));
            await host.ConflictAsync("exposure_receipt_recorded", reviewer, exposures, Receipt(NewId(), report));
            await Forbidden(coordinator, exposures, Receipt(NewId(), notice));
            var closure = NewId();
            for (var attempt = 0; attempt < 2; attempt++) item = await Ok(reviewer, exposures, Close(closure, first));
            await host.ConflictAsync("exposure_closed", reviewer, exposures, Notify(NewId(), first, "notice", Day(0)));
            await host.ConflictAsync("exposure_closed", reviewer, exposures, Close(NewId(), first));
            Check(item.GetProperty("status").GetString() == "closed" && item.GetProperty("notifications").GetArrayLength() == 2
                && item.GetProperty("notifications").EnumerateArray().Single(x => x.GetProperty("id").GetString() == report)
                    .GetProperty("receipt").GetProperty("id").GetString() == receipt, $"The closed exposure is wrong: {item}");
            await Forbidden(exposed, records);

            // Reporting the export exposure in time and closing it lets the export be opened again.
            item = await Ok(reviewer, exposures, Notify(NewId(), second, "report", Day(0), "Synthetic bureau of early intervention"));
            Check(item.GetProperty("status").GetString() == "reported", $"A report in time is not marked: {item}");
            await Ok(reviewer, exposures, Close(NewId(), second));
            await exports.OpenAsync(Agency, reviewer, caseId, export, CancellationToken.None);

            var list = (await Ok(reviewer, exposures)).GetProperty("exposures").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToArray();
            Check(list.Length == 2 && list[0] == second && list[1] == first, "The exposure list is wrong.");
            Check((await Ok(reviewer, $"{exposures}/{first}")).GetProperty("viewers").GetArrayLength() >= 3, "The exposure page has no viewers.");
            await Forbidden(coordinator, $"{exposures}/{first}");

            // The reviewer export holds every record.
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-EX-EXPORT-AFTER", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, count) in new[] { ("exposure", 2), ("exposure_access_stop", 1), ("exposure_notification", 3),
                ("exposure_receipt", 1), ("exposure_closure", 2) })
                Check(SectionIds(exported, section).Length == count, $"The export does not hold every {section}.");

            foreach (var table in new[] { "exposure", "exposure_access_stop", "exposure_notification", "exposure_receipt", "exposure_closure" })
                foreach (var change in new[] { $"UPDATE {table} SET agency_id=agency_id", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','exposure','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_exposure_record(text,jsonb)','EXECUTE')
                    AND has_function_privilege('eisc_runtime','eisc_export_release_check(text)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_exposure_record(text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_exposure_viewers(text,text,text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('exposure_opened','exposure_report','exposure_notice',
                        'exposure_receipt','exposure_closed')) =
                    (SELECT count(*) FROM exposure)+(SELECT count(*) FROM exposure_notification)
                        +(SELECT count(*) FROM exposure_receipt)+(SELECT count(*) FROM exposure_closure)
                """), "The audit history does not match the records.");
            await Execute(admin, "SELECT set_config('eisc.m27_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m27_saved_agency'),false)");
            Console.WriteLine("M27_EXPOSURE_RECORD_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
