using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Part 4 of M24: the closing reason, the signed form, its transmission and the official exit are separate facts.
    // A withdrawal signed and sent shows no official exit (EI-19). When the team found the child not eligible, the
    // reason must be ineligibility and no signature is asked for (EI-20). The closing page waits for the reason, a
    // signed form for a withdrawal, and the official exit. Staying past age three ends on August 31 or December 31.
    private static async Task VerifyM24ClosingFactsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M24-EXIT-COORD", reviewer = "M24-EXIT-REVIEW", outsider = "M24-EXIT-OUT";
        const string withdrawn = "M24-EXIT-WITHDRAWN", ineligible = "M24-EXIT-INELIGIBLE";
        static string Page(string caseId) => $"/api/workspace/cases/{caseId}/transition";
        static string Facts(string caseId) => Page(caseId) + "/closing";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m24-exit-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        var birth = today.AddYears(-3).AddMonths(3);
        var third = birth.AddYears(3);

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    SELECT 'AGY-A',id||'-CHILD','child',true,'Exit '||id,'{{birth:yyyy-MM-dd}}','TEST',now()
                    FROM (VALUES ('{{withdrawn}}'),('{{ineligible}}')) c(id);
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',k.id,'child_id',k.id||'-CHILD','ei_number',k.id||'-100',
                        'referral_date','{{Day(-300)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).*
                    FROM "case" c, (VALUES ('{{withdrawn}}'),('{{ineligible}}')) k(id) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',k.id||'-'||account||'-'||scope,k.id,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','transition'),
                        ('{{outsider}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope),
                        (VALUES ('{{withdrawn}}'),('{{ineligible}}')) k(id);
                    -- The team found the second child not eligible. Only the finding matters here, so its documents are not made.
                    SET session_replication_role=replica;
                    INSERT INTO evaluation_team_conclusion(agency_id,case_id,report_document_id,team_document_id,reviewer_id,report_hash,disposition,finding,created_at,outcome)
                    VALUES ('AGY-A','{{ineligible}}','M24-EXIT-REPORT','M24-EXIT-TEAM','{{reviewer}}',repeat('e',64),'verified','Synthetic finding',now(),'not_eligible');
                    SET session_replication_role=origin;
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(object body) =>
                Check((await host.SendAsync(coordinator, Facts(withdrawn), body)).Status == HttpStatusCode.BadRequest, "Accepted: " + JsonSerializer.Serialize(body));
            async Task<JsonElement> Closing(string caseId) => (await Ok(reviewer, Page(caseId))).GetProperty("closing");
            async Task<string[]> CloseBlockers(string caseId) =>
                [.. (await Ok(coordinator, $"/api/workspace/cases/{caseId}/closing")).GetProperty("steps").EnumerateArray()
                    .Single(s => s.GetProperty("operation").GetString() == "close_ei").GetProperty("blockers").EnumerateArray().Select(b => b.GetString()!)];
            static object Fact(string id, string kind, string on, string source = "Parent", string? reason = null, string? requested = null,
                string? reference = null) => new { id, kind, occurredOn = on, source, reason, requestedOn = requested, reference, note = (string?)null };
            static object Reason(string reason, string on) => Fact(NewId(), "reason", on, "Parent, by phone", reason, on);

            await Forbidden(outsider, Facts(withdrawn), Reason("withdrawal", Day()));
            await Forbidden(reviewer, Facts(withdrawn), Reason("withdrawal", Day()));
            foreach (var body in new[] { Fact("short", "reason", Day(), reason: "withdrawal", requested: Day()), Fact(NewId(), "exit", Day()),
                Fact(NewId(), "reason", Day(), reason: "bored", requested: Day()), Fact(NewId(), "reason", Day(), reason: "withdrawal"),
                Fact(NewId(), "form_sent", Day()), Fact(NewId(), "official_exit", Day(1), reference: "STATE-1"),
                Fact(NewId(), "form_signed", Day(), reference: "X-1"), Fact(NewId(), "reason", Day(), reason: "withdrawal", requested: Day(400)) })
                await Invalid(body);

            // EI-19: a withdrawal signed on one day and sent the next shows no official exit.
            Check((await CloseBlockers(withdrawn)).Contains("closing_reason_required"), "A case closes without a reason.");
            await host.ConflictAsync("closing_needs_reason", coordinator, Facts(withdrawn), Fact(NewId(), "official_exit", Day(), "State record", reference: "STATE-1"));
            await host.ConflictAsync("closing_needs_ineligible_finding", coordinator, Facts(withdrawn), Reason("not_eligible", Day(-5)));
            var reason = Reason("withdrawal", Day(-5));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, Facts(withdrawn), reason);
            Check((await CloseBlockers(withdrawn)).Contains("closure_form_signature_required"), "A withdrawal closes without a signature.");
            await host.ConflictAsync("closing_needs_signed_form", coordinator, Facts(withdrawn), Fact(NewId(), "form_sent", Day(-2), "Fax", reference: "FAX-1"));
            await Ok(coordinator, Facts(withdrawn), Fact(NewId(), "form_signed", Day(-3), "Parent, signed in person"));
            await Ok(coordinator, Facts(withdrawn), Fact(NewId(), "form_sent", Day(-2), "Fax to the state", reference: "FAX-1"));
            var closing = await Closing(withdrawn);
            Check(closing.GetProperty("officialExit").ValueKind == JsonValueKind.Null && closing.GetProperty("gate").GetString() == "official_exit_required"
                && closing.GetProperty("reason").GetString() == "withdrawal" && (await CloseBlockers(withdrawn)).Contains("official_exit_required"),
                $"Signing and sending set an exit: {closing}");
            await Ok(coordinator, Facts(withdrawn), Fact(NewId(), "official_exit", Day(-1), "State record", reference: "STATE-EXIT-1"));
            closing = await Closing(withdrawn);
            var blockers = await CloseBlockers(withdrawn);
            Check(closing.GetProperty("officialExit").GetProperty("on").GetString() == Day(-1) && closing.GetProperty("gate").ValueKind == JsonValueKind.Null
                && !blockers.Any(b => b is "closing_reason_required" or "closure_form_signature_required" or "official_exit_required")
                && closing.GetProperty("eiEndsOn").GetString() == third.AddDays(-1).ToString("yyyy-MM-dd") && !closing.GetProperty("continues").GetBoolean(),
                $"The official exit is shown wrongly: {closing} {string.Join(",", blockers)}");

            // Staying past age three: an eligible decision before the birthday and the family's choice to stay.
            await Ok(coordinator, Page(withdrawn) + "/steps", new { id = NewId(), kind = "committee_decision", occurredOn = Day(), source = "CPSE notice",
                note = "Found eligible", eligible = true, choice = (string?)null, assessmentsDone = (bool?)null, missing = (string?)null, parentJoined = (bool?)null, place = (string?)null });
            Check(!(await Closing(withdrawn)).GetProperty("continues").GetBoolean(), "A decision alone extends EI.");
            await Ok(coordinator, Page(withdrawn) + "/steps", new { id = NewId(), kind = "family_choice", occurredOn = Day(), source = "Parent",
                note = "Stay in EI", eligible = (bool?)null, choice = "stay_in_ei", assessmentsDone = (bool?)null, missing = (string?)null, parentJoined = (bool?)null, place = (string?)null });
            closing = await Closing(withdrawn);
            var end = new DateOnly(third.Year, third.Month <= 8 ? 8 : 12, 31).ToString("yyyy-MM-dd");
            Check(closing.GetProperty("continues").GetBoolean() && closing.GetProperty("eiEndsOn").GetString() == end, $"The continuation ends wrongly: {closing}");

            // EI-20: found not eligible, so the reason is ineligibility and no signature is asked for.
            await host.ConflictAsync("closing_reason_ineligible", coordinator, Facts(ineligible), Reason("withdrawal", Day()));
            await Ok(coordinator, Facts(ineligible), Reason("not_eligible", Day()));
            await Ok(coordinator, Facts(ineligible), Fact(NewId(), "form_sent", Day(), "Mail to the state", reference: "MAIL-1"));
            closing = await Closing(ineligible);
            Check(closing.GetProperty("foundIneligible").GetBoolean() && closing.GetProperty("gate").GetString() == "official_exit_required",
                $"An ineligible child needs a signature: {closing}");

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, withdrawn, "M24-EXIT", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, withdrawn, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "case_closing_fact").Length == await Count(admin, $"SELECT count(*) FROM case_closing_fact WHERE case_id='{withdrawn}'"),
                "The export misses a closing fact.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{withdrawn}'");
            await host.ConflictAsync("document_case_closed", coordinator, Facts(withdrawn), Reason("moved_away", Day()));
            foreach (var change in new[] { "UPDATE case_closing_fact SET note=note", "DELETE FROM case_closing_fact", "TRUNCATE case_closing_fact" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','case_closing_fact','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='case_closing_fact'::regclass)
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_(closing_(fact|gate|gate_on|found_ineligible)|transition_view(_transfer)?)$'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                """), "Unexpected closing fact privileges.");
            // Each saved fact of these cases wrote its audit event. Other suites add fixtures directly.
            Check(await True(admin, $"SELECT (SELECT count(*) FROM audit_event WHERE action='closing_fact' AND target_id IN ('{withdrawn}','{ineligible}'))"
                + $"=(SELECT count(*) FROM case_closing_fact WHERE case_id IN ('{withdrawn}','{ineligible}'))"), "A closing fact has no audit event.");
            await Console.Out.WriteLineAsync("M24_CLOSING_FACTS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
