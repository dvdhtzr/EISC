using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Part 3 of M24: each kind of document needs its own permission, each transfer keeps its exact list, and a
    // document is delivered only when a receipt lists it. A receipt for five forms leaves the evaluation reports
    // undelivered (EI-16), and a document already on a receipt is not sent again.
    private static async Task VerifyM24TransitionTransferAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M24-XFER-COORD", reviewer = "M24-XFER-REVIEW", outsider = "M24-XFER-OUT", caseId = "M24-XFER-CASE";
        const string page = $"/api/workspace/cases/{caseId}/transition";
        const string permissions = page + "/permissions", transfers = page + "/transfers", receipts = page + "/receipts";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m24-transfer-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        string[] forms = ["IFSP", "Transition plan", "Progress notes", "Referral form", "Consent form"];

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','M24-XFER-CHILD','child',true,'Di Transfer','{{today.AddYears(-3).AddMonths(3):yyyy-MM-dd}}','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','M24-XFER-CHILD','ei_number','M24-XFER-100',
                        'referral_date','{{Day(-300)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','transition'),
                        ('{{outsider}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string path, object body) =>
                Check((await host.SendAsync(coordinator, path, body)).Status == HttpStatusCode.BadRequest, "Accepted: " + JsonSerializer.Serialize(body));
            static object Permission(string id, string covers, string on) => new { id, covers, signedOn = on, signedBy = "Parent", note = (string?)null };
            static object Doc(string name, string category = "form") => new { name, category };
            static object Transfer(string id, string on, params object[] documents) =>
                new { id, sentOn = on, channel = "District transfer system", documents, note = (string?)null };
            static object Receipt(string id, string transfer, string on, params string[] documents) =>
                new { id, transferId = transfer, receivedOn = on, reference = "RCPT-100", documents };

            var early = NewId();
            await Forbidden(outsider, permissions, Permission(NewId(), "forms", Day()));
            await Forbidden(reviewer, transfers, Transfer(NewId(), Day(), Doc("IFSP")));
            foreach (var body in new[] { Permission("short", "forms", Day()), Permission(NewId(), "all", Day()), Permission(NewId(), "forms", Day(1)) })
                await Invalid(permissions, body);
            foreach (var body in new object[] { Transfer(NewId(), Day()), Transfer(NewId(), Day(), Doc("IFSP", "other")), Transfer(NewId(), Day(), Doc("IFSP"), Doc("ifsp")),
                Transfer(NewId(), Day(1), Doc("IFSP")), new { id = NewId(), sentOn = Day(), channel = "X", documents = new[] { Doc("IFSP") }, note = (string?)null },
                new { id = NewId(), sentOn = Day(), channel = "Mail", documents = new object[] { new { name = "IFSP", category = "form", extra = 1 } }, note = (string?)null } })
                await Invalid(transfers, body);

            // No permission, no transfer; the forms permission does not cover the evaluation reports.
            await host.ConflictAsync("transition_needs_forms_permission", coordinator, transfers, Transfer(early, Day(-2), Doc("IFSP")));
            var formsPermission = Permission(NewId(), "forms", Day(-2));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, permissions, formsPermission);
            await host.ConflictAsync("transition_needs_report_permission", coordinator, transfers,
                Transfer(NewId(), Day(-1), Doc("IFSP"), Doc("Evaluation report", "evaluation_report")));
            await Ok(coordinator, permissions, Permission(NewId(), "evaluation_reports", Day(-1)));

            // EI-16: seven documents sent, a receipt for the five forms.
            var sent = NewId();
            var transfer = Transfer(sent, Day(-1), [.. forms.Select(f => Doc(f)), Doc("Evaluation report", "evaluation_report"), Doc("Speech assessment", "evaluation_report")]);
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, transfers, transfer);
            await host.ConflictAsync("transition_transfer_reused", coordinator, transfers, Transfer(sent, Day(-1), Doc("IFSP")));
            await Invalid(receipts, Receipt(NewId(), sent, Day(-2), "IFSP"));
            await Invalid(receipts, Receipt(NewId(), NewId(), Day(), "IFSP"));
            await host.ConflictAsync("transition_receipt_not_sent", coordinator, receipts, Receipt(NewId(), sent, Day(), "Health form"));
            await Ok(coordinator, receipts, Receipt(NewId(), sent, Day(), [.. forms.Select(f => f.ToLowerInvariant())]));
            var shown = (await Ok(reviewer, page)).GetProperty("transfers").EnumerateArray().Single();
            var delivered = shown.GetProperty("documents").EnumerateArray().ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("delivered").GetBoolean());
            Check(forms.All(f => delivered[f]) && !delivered["Evaluation report"] && !delivered["Speech assessment"]
                && shown.GetProperty("receipts")[0].GetProperty("documents")[0].GetString() == "IFSP", $"Delivery is shown wrongly: {shown}");

            // A delivered document is not sent again; an undelivered one can be.
            await host.ConflictAsync("transition_document_delivered", coordinator, transfers, Transfer(NewId(), Day(), Doc("ifsp")));
            await Ok(coordinator, transfers, Transfer(NewId(), Day(), Doc("Evaluation report", "evaluation_report")));

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M24-XFER", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var table in new[] { "transition_permission", "transition_transfer", "transition_receipt" })
                Check(SectionIds(exported, table).Length == await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), "The export misses " + table);
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, permissions, Permission(NewId(), "forms", Day()));
            foreach (var table in new[] { "transition_permission", "transition_transfer", "transition_receipt" })
                foreach (var change in new[] { $"UPDATE {table} SET id=id", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['transition_permission','transition_transfer','transition_receipt']) t
                        WHERE has_table_privilege('eisc_runtime',t,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                            OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_transition_(permission|transfer|receipt|view|view_steps)$'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('transition_permission','transition_transfer','transition_receipt'))
                        =(SELECT (SELECT count(*) FROM transition_permission)+(SELECT count(*) FROM transition_transfer)+(SELECT count(*) FROM transition_receipt))
                """), "Unexpected transfer privileges or audit history.");
            await Console.Out.WriteLineAsync("M24_TRANSITION_TRANSFER_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
