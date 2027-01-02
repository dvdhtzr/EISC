using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M27 part 2. Each case shows until when its records are kept: six years after the last service day unless an
    // approved retention value says longer. A supervisor with the case's reviewer export places and lifts a legal hold
    // with its reason. Every value is invented.
    private static async Task VerifyM27RetentionHoldsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M27-RH-COORD", reviewer = "M27-RH-REVIEW", approver = "M27-RH-APPROVE", stranger = "M27-RH-STRANGER",
            biller = "M27-RH-BILLER", caseId = "M27-RH-CASE", child = "M27-RH-CHILD", bare = "M27-RH-BARE", bareChild = "M27-RH-BARE-CHILD";
        const string page = $"/api/workspace/cases/{caseId}/records", holds = page + "/holds";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m27-retention-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        string Years(int offset, int years) => today.AddDays(offset).AddYears(years).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (approver, "supervisor"), (stranger, "supervisor"), (biller, "biller")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Sage Retained','2024-05-06','TEST',now()),
                        ('AGY-A','{{bareChild}}','child',true,'Ash Unserved','2024-09-10','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',x.id,'child_id',x.child,'ei_number',x.ei,
                        'referral_date','{{Day(-300)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{caseId}}','{{child}}','M27-RH-100'),('{{bare}}','{{bareChild}}','M27-RH-101')) x(id,child,ei)
                        WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||c||'-'||scope,c,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{biller}}','biller','billing')) a(account,role,scope) CROSS JOIN (VALUES ('{{caseId}}'),('{{bare}}')) k(c);
                    -- Two coordination contacts; the later one is the last service day.
                    INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                        source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
                    SELECT agency_id,'M27-RH-'||d,'{{caseId}}',kind,'{{coordinator}}',channel,x.s,x.s+interval '9 minutes',
                        confirmed_facts,source_blob_id,x.s,clock_timestamp(),created_by,clock_timestamp()
                    FROM event CROSS JOIN (VALUES (40),(20)) v(d)
                    CROSS JOIN LATERAL (SELECT (current_date-v.d)::timestamp AT TIME ZONE 'America/New_York'+interval '15 hours' AS s) x
                    WHERE event.id='E01';
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            static JsonElement Class(JsonElement view, string name) => view.GetProperty("retention").EnumerateArray()
                .Single(x => x.GetProperty("recordClass").GetString() == name);

            // Without an approved value, six years after the last service day, and after the referral when none.
            var view = await Ok(coordinator, page);
            var record = Class(view, "case_record");
            Check(record.GetProperty("years").GetInt32() == 6 && record.GetProperty("from").GetString() == Day(-20)
                && record.GetProperty("keepUntil").GetString() == Years(-20, 6) && !view.GetProperty("held").GetBoolean()
                && !view.GetProperty("holds").GetBoolean() && view.GetProperty("policy").GetProperty("id").ValueKind == JsonValueKind.Null,
                $"The default retention is wrong: {view}");
            Check(Class(view, "billing_record").GetProperty("keepUntil").ValueKind == JsonValueKind.Null, "A case without billing has a billing date.");
            var unserved = Class(await Ok(coordinator, $"/api/workspace/cases/{bare}/records"), "case_record");
            Check(unserved.GetProperty("fromReferral").GetBoolean() && unserved.GetProperty("keepUntil").GetString() == Years(-300, 6),
                $"A case without service is not kept from its referral: {unserved}");
            await Forbidden(stranger, page);
            await Forbidden(biller, page);

            // An approved value that keeps case records longer.
            const string policies = "/api/workspace/policy-values";
            var retention = NewId();
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, policies + "/proposals", new
            {
                id = NewId(), ruleId = "M27-RETENTION-BAD", activity = "record_retention", source = "Synthetic records schedule",
                section = "Retention", effectiveFrom = Day(-1), effectiveTo = (string?)null, basis = "invented",
                value = new { case_record_years = 5, billing_record_years = 6, custodian = "Synthetic records office" }
            }, "Fewer than six years was proposed");
            await Ok(reviewer, policies + "/proposals", new
            {
                id = retention, ruleId = "M27-RETENTION", activity = "record_retention", source = "Synthetic records schedule",
                section = "Retention", effectiveFrom = Day(-1), effectiveTo = (string?)null, basis = "invented",
                value = new { case_record_years = 8, billing_record_years = 7, custodian = "Synthetic records office" }
            });
            await Ok(approver, $"{policies}/proposals/{retention}/decision", new { decision = "approved", reason = "Checked against the synthetic schedule" });
            view = await Ok(reviewer, page);
            Check(Class(view, "case_record").GetProperty("keepUntil").GetString() == Years(-20, 8)
                && view.GetProperty("policy").GetProperty("custodian").GetString() == "Synthetic records office"
                && view.GetProperty("holds").GetBoolean(), $"The approved retention is not used: {view}");

            // Holds: placed once, one at a time, lifted once, only by the supervisor with the export.
            object Place(string id, string reason = "Synthetic litigation notice") => new { kind = "place", id, reason };
            object Lift(string id, string holdId, string reason = "Synthetic matter closed") => new { kind = "lift", id, holdId, reason };
            await Forbidden(coordinator, holds, Place(NewId()));
            await Forbidden(stranger, holds, Place(NewId()));
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, holds, Place(NewId(), "no"), "A hold without a reason was placed");
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, holds, new { kind = "freeze", id = NewId(), reason = "Synthetic" },
                "An unknown kind was accepted");
            var hold = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, holds, Place(hold));
            await host.ConflictAsync("legal_hold_reused", reviewer, holds, Place(hold, "Another reason"));
            await host.ConflictAsync("legal_hold_in_place", reviewer, holds, Place(NewId()));
            Check((await Ok(coordinator, page)).GetProperty("held").GetBoolean(), "The hold does not show.");
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, holds, Lift(NewId(), NewId()), "An unknown hold was lifted");
            var lift = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, holds, Lift(lift, hold));
            await host.ConflictAsync("legal_hold_lifted", reviewer, holds, Lift(NewId(), hold));
            view = await Ok(coordinator, page);
            Check(!view.GetProperty("held").GetBoolean() && view.GetProperty("holdHistory").GetArrayLength() == 1
                && view.GetProperty("holdHistory")[0].GetProperty("release").GetProperty("reason").GetString() == "Synthetic matter closed",
                $"The lifted hold is wrong: {view}");
            await Ok(reviewer, holds, Place(NewId(), "Synthetic second notice"));
            Check(await True(admin, $"SELECT eisc_case_held('AGY-A','{caseId}') AND NOT eisc_case_held('AGY-A','{bare}')"), "The hold check is wrong.");

            // The reviewer export holds every hold and release.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-RH-EXPORT", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "legal_hold").Length == 2 && SectionIds(exported, "legal_hold_release").Length == 1,
                "The export does not hold every hold.");

            foreach (var table in new[] { "legal_hold", "legal_hold_release" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','legal_hold','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','legal_hold_release','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_records_hold(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_records_hold(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_case_held(text,text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('legal_hold_placed','legal_hold_lifted')) =
                    (SELECT count(*) FROM legal_hold)+(SELECT count(*) FROM legal_hold_release)
                """), "The audit history does not match the holds.");
            await Execute(admin, "SELECT set_config('eisc.m27_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m27_saved_agency'),false)");
            Console.WriteLine("M27_RETENTION_HOLDS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
