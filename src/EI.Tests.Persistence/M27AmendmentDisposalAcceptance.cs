using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M27 part 3a. A parent's amendment request is accepted with the change made, or refused with the day the parent
    // was told of the right to a hearing. A destruction request is recorded. An administrator approves a disposal only
    // for a closed case whose retention dates have passed and that has no legal hold. Every value is invented.
    private static async Task VerifyM27AmendmentDisposalAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M27-AD-COORD", reviewer = "M27-AD-REVIEW", manager = "M27-AD-ADMIN", biller = "M27-AD-BILLER",
            recent = "M27-AD-RECENT", old = "M27-AD-OLD", open = "M27-AD-OPEN";
        const string disposals = "/api/admin/disposals";
        string Page(string caseId) => $"/api/workspace/cases/{caseId}/records";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m27-disposal-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (manager, "admin"), (biller, "biller")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    SELECT 'AGY-A',x.id||'-CHILD','child',true,x.name,'2018-03-04','TEST',now()
                    FROM (VALUES ('{{recent}}','Rory Recent'),('{{old}}','Olive Elder'),('{{open}}','Opal Ongoing')) x(id,name);
                    -- A closed case referred 20 days ago, one referred 20 years ago with no service, and an open one.
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',x.id,'child_id',x.id||'-CHILD','ei_number',x.ei,
                        'referral_date',x.referral,'assigned_coordinator_id','{{coordinator}}','status',x.status))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{recent}}','M27-AD-100','{{Day(-20)}}','closed'),('{{old}}','M27-AD-101','{{Day(-7305)}}','closed'),
                            ('{{open}}','M27-AD-102','{{Day(-3000)}}','open')) x(id,ei,referral,status)
                        WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||c||'-'||scope,c,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{biller}}','biller','billing')) a(account,role,scope)
                    CROSS JOIN (VALUES ('{{recent}}'),('{{old}}'),('{{open}}')) k(c);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Invalid(string actor, string path, object body) =>
                host.ExpectAsync(HttpStatusCode.BadRequest, actor, path, body, "An invalid record was accepted: " + JsonSerializer.Serialize(body));
            var requests = Page(recent) + "/requests";

            // An amendment request, accepted with the change made.
            object Amendment(string id, string change = "Correct the spelling of the street") => new
            {
                kind = "amendment", id, receivedOn = Day(-2), requestedBy = "Parent of the child", recordNamed = "Intake note", requestedChange = change
            };
            var accepted = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, requests, Amendment(accepted));
            await host.ConflictAsync("records_request_reused", coordinator, requests, Amendment(accepted, "Another change"));
            await Invalid(coordinator, requests, new { kind = "amendment", id = NewId(), receivedOn = Day(1), requestedBy = "Parent", recordNamed = "Note", requestedChange = "Change" });
            await Forbidden(coordinator, requests, new
            {
                kind = "decision", id = NewId(), requestId = accepted, decision = "accepted", decidedOn = Day(0), reason = "The parent is right",
                changeMade = "Street corrected", hearingNoticeOn = (string?)null
            });
            await Invalid(reviewer, requests, new
            {
                kind = "decision", id = NewId(), requestId = accepted, decision = "accepted", decidedOn = Day(0), reason = "The parent is right",
                changeMade = (string?)null, hearingNoticeOn = (string?)null
            });
            var decision = NewId();
            object Accept(string id) => new
            {
                kind = "decision", id, requestId = accepted, decision = "accepted", decidedOn = Day(0), reason = "The parent is right",
                changeMade = "Street corrected in a linked correction", hearingNoticeOn = (string?)null
            };
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, requests, Accept(decision));
            await host.ConflictAsync("amendment_decided", reviewer, requests, Accept(NewId()));

            // A refused one needs the day the parent was told of the right to a hearing.
            var refused = NewId();
            await Ok(reviewer, requests, Amendment(refused, "Remove the evaluation finding"));
            await Invalid(reviewer, requests, new
            {
                kind = "decision", id = NewId(), requestId = refused, decision = "refused", decidedOn = Day(0), reason = "The finding is accurate",
                changeMade = (string?)null, hearingNoticeOn = (string?)null
            });
            await Ok(reviewer, requests, new
            {
                kind = "decision", id = NewId(), requestId = refused, decision = "refused", decidedOn = Day(0), reason = "The finding is accurate",
                changeMade = (string?)null, hearingNoticeOn = Day(0)
            });
            var view = await Ok(coordinator, Page(recent));
            var amendments = view.GetProperty("amendments").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!);
            Check(amendments[accepted].GetProperty("decision").GetProperty("changeMade").GetString() == "Street corrected in a linked correction"
                && amendments[refused].GetProperty("decision").GetProperty("hearingNoticeOn").GetString() == Day(0),
                $"The amendment decisions are wrong: {view}");
            await Forbidden(biller, Page(recent));

            // A destruction request, then the administrator's list and approvals.
            var destruction = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await Ok(coordinator, requests, new { kind = "destruction", id = destruction, receivedOn = Day(0), requestedBy = "Parent of the child", scope = "All records" });
            Check(view.GetProperty("disposal").GetProperty("blockedBy").GetString() == "retention_running", "A recent case may be disposed of.");
            await Forbidden(reviewer, disposals);
            await Forbidden(coordinator, disposals);
            var list = (await Ok(manager, disposals)).GetProperty("cases").EnumerateArray().ToDictionary(x => x.GetProperty("caseId").GetString()!);
            Check(!list.ContainsKey(open) && list[recent].GetProperty("blockedBy").GetString() == "retention_running"
                && list[old].GetProperty("blockedBy").ValueKind == JsonValueKind.Null
                && list[recent].GetProperty("destructionRequests").GetArrayLength() == 1, "The disposal list is wrong.");
            object Approve(string id, string caseId, string basis = "retention_reached", string? request = null) => new
            {
                id, caseId, basis, destructionRequestId = request, reason = "Synthetic retention review"
            };
            await host.ConflictAsync("disposal_retention_running", manager, disposals, Approve(NewId(), recent, "destruction_request", destruction));
            await host.ConflictAsync("disposal_case_open", manager, disposals, Approve(NewId(), open));
            await host.ExpectAsync(HttpStatusCode.BadRequest, manager, disposals, Approve(NewId(), old, "destruction_request", destruction),
                "Another case's destruction request was used");
            await Forbidden(reviewer, disposals, Approve(NewId(), old));

            // A legal hold blocks the approval.
            var hold = NewId();
            await Ok(reviewer, Page(old) + "/holds", new { kind = "place", id = hold, reason = "Synthetic litigation notice" });
            await host.ConflictAsync("disposal_legal_hold", manager, disposals, Approve(NewId(), old));
            await Ok(reviewer, Page(old) + "/holds", new { kind = "lift", id = NewId(), holdId = hold, reason = "Synthetic matter closed" });
            var approval = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(manager, disposals, Approve(approval, old));
            await host.ConflictAsync("disposal_reused", manager, disposals, new { id = approval, caseId = old, basis = "retention_reached", destructionRequestId = (string?)null, reason = "Other" });
            await host.ConflictAsync("disposal_approved", manager, disposals, Approve(NewId(), old));
            var shown = (await Ok(coordinator, Page(old))).GetProperty("disposal");
            Check(shown.GetProperty("approval").GetProperty("id").GetString() == approval && shown.GetProperty("blockedBy").GetString() == "approved",
                $"The approval does not show: {shown}");

            // The reviewer export holds every record.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            foreach (var (caseId, sections) in new[] {
                (recent, new[] { ("amendment_request", 2), ("amendment_decision", 2), ("destruction_request", 1) }),
                (old, new[] { ("disposal_approval", 1) }) })
            {
                var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M27-AD-EXPORT-" + caseId, "internal_review", "Synthetic lead"), CancellationToken.None);
                var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
                foreach (var (section, count) in sections)
                    Check(SectionIds(exported, section).Length == count, $"The export of {caseId} does not hold every {section}.");
            }

            foreach (var table in new[] { "amendment_request", "amendment_decision", "destruction_request", "disposal_approval" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','disposal_approval','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','amendment_request','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_disposal_approve(text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_disposal_approve(text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_disposal_gate(text,text,date)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('amendment_request','amendment_accepted','amendment_refused',
                        'destruction_request','disposal_approved')) =
                    (SELECT count(*) FROM amendment_request)+(SELECT count(*) FROM amendment_decision)
                        +(SELECT count(*) FROM destruction_request)+(SELECT count(*) FROM disposal_approval)
                """), "The audit history does not match the records.");
            await Execute(admin, "SELECT set_config('eisc.m27_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m27_saved_agency'),false)");
            Console.WriteLine("M27_AMENDMENT_DISPOSAL_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
