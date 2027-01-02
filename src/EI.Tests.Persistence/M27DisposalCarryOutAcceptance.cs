using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M27 part 3b. A supervisor who did not approve it carries out an approved disposal. The case's records and the
    // document and export files only that case used are gone, the child's identifying details are blanked, the audit
    // entries and the hashes of the deleted records stay, the audit chain still verifies, and the register names the
    // disposal, so a database that lacks it reports it as outstanding. Every value is invented.
    private static async Task VerifyM27DisposalCarryOutAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M27-DC-COORD", reviewer = "M27-DC-REVIEW", manager = "M27-DC-ADMIN", both = "M27-DC-BOTH",
            old = "M27-DC-OLD", other = "M27-DC-OTHER", twin = "M27-DC-TWIN";
        const string disposals = "/api/admin/disposals";
        string Page(string caseId) => $"/api/workspace/cases/{caseId}/records";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m27-carry-" + Guid.NewGuid().ToString("N"));
        var register = DisposalRegister.PathFor(blobs);
        static string NewId() => Guid.NewGuid().ToString("N");
        static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        var own = Encoding.UTF8.GetBytes("Synthetic note of the old case " + NewId());
        var shared = Encoding.UTF8.GetBytes("Synthetic note two cases use " + NewId());
        Directory.CreateDirectory(Path.Combine(blobs, "originals"));
        foreach (var bytes in new[] { own, shared }) await File.WriteAllBytesAsync(Path.Combine(blobs, "originals", Sha(bytes)), bytes);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (manager, "admin"), (both, "admin")],
                () => Execute(admin, $$"""
                    UPDATE user_account SET roles=roles||ARRAY['supervisor'] WHERE agency_id='AGY-A' AND id='{{both}}';
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    SELECT 'AGY-A',x.id||'-CHILD','child',true,x.name,'2004-03-04','TEST',now()
                    FROM (VALUES ('{{old}}','Orla Oldfield'),('{{other}}','Otto Other'),('{{twin}}','Tess Twin')) x(id,name);
                    -- Two closed cases referred 20 years ago, with no service, and an open one.
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',x.id,'child_id',x.id||'-CHILD','ei_number',x.ei,
                        'referral_date',x.referral,'assigned_coordinator_id','{{coordinator}}','status',x.status))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{old}}','M27-DC-100','{{Day(-7305)}}','closed'),('{{twin}}','M27-DC-101','{{Day(-7305)}}','closed'),
                            ('{{other}}','M27-DC-102','{{Day(-30)}}','open')) x(id,ei,referral,status)
                        WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||c||'-'||scope,c,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{both}}','supervisor','audit_export')) a(account,role,scope)
                    CROSS JOIN (VALUES ('{{old}}'),('{{other}}'),('{{twin}}')) k(c);
                    -- A document only the old case uses, and one the open case uses too.
                    INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at) VALUES
                        ('AGY-A','M27-DC-OWN','originals','{{Sha(own)}}',{{own.Length}},'text/plain','TEST',now()),
                        ('AGY-A','M27-DC-SHARED','originals','{{Sha(shared)}}',{{shared.Length}},'text/plain','TEST',now());
                    INSERT INTO event SELECT (jsonb_populate_record(e,jsonb_build_object('id',x.id,'case_id',x.c,'source_blob_id',x.b,
                        'prev_event_id',null))).* FROM event e
                        CROSS JOIN (VALUES ('M27-DC-EV-OWN','{{old}}','M27-DC-OWN'),('M27-DC-EV-SHARED','{{old}}','M27-DC-SHARED'),
                            ('M27-DC-EV-OTHER','{{other}}','M27-DC-SHARED')) x(id,c,b)
                        WHERE e.id=(SELECT min(id) FROM event WHERE case_id='DEMO-001' AND source_blob_id IS NOT NULL);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            var carry = Page(old) + "/disposal";

            // Records of the old case that the disposal must delete, and a reviewer export whose files it must remove.
            await Ok(coordinator, Page(old) + "/requests", new
            {
                kind = "amendment", id = NewId(), receivedOn = Day(-1), requestedBy = "Parent of the child", recordNamed = "Intake note",
                requestedChange = "Correct the street of Orla Oldfield"
            });
            await Ok(coordinator, Page(old) + "/requests", new
            {
                kind = "destruction", id = NewId(), receivedOn = Day(0), requestedBy = "Parent of the child", scope = "All records"
            });
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, old, "M27-DC-EXPORT", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exportFiles = Directory.GetFiles(Path.Combine(blobs, "exports")).Select(Path.GetFileName).ToHashSet();
            Check(exportFiles.Count >= 2, "The export wrote no files.");

            // Nothing before the approval, then the administrator approves.
            object Carry(string id, string? approval, string reason = "Synthetic disposal checked") => new { id, approvalId = approval, reason };
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, carry, Carry(NewId(), NewId()), "A disposal without approval was carried out");
            var approval = NewId();
            await Ok(manager, disposals, new { id = approval, caseId = old, basis = "retention_reached", destructionRequestId = (string?)null, reason = "Synthetic review" });
            var twinApproval = NewId();
            await Ok(both, disposals, new { id = twinApproval, caseId = twin, basis = "retention_reached", destructionRequestId = (string?)null, reason = "Synthetic review" });

            // Only a supervisor with the case's reviewer export who did not approve it carries it out.
            await Forbidden(coordinator, carry, Carry(NewId(), approval));
            await Forbidden(manager, carry, Carry(NewId(), approval));
            await host.ConflictAsync("disposal_same_person", both, Page(twin) + "/disposal", Carry(NewId(), twinApproval));

            // A hold placed after the approval stops it.
            var hold = NewId();
            await Ok(reviewer, Page(old) + "/holds", new { kind = "place", id = hold, reason = "Synthetic litigation notice" });
            await host.ConflictAsync("disposal_legal_hold", reviewer, carry, Carry(NewId(), approval));
            await Ok(reviewer, Page(old) + "/holds", new { kind = "lift", id = NewId(), holdId = hold, reason = "Synthetic matter closed" });
            var kept = await Scalar(admin, $"SELECT count(*) FROM audit_event WHERE target_id='{old}'");

            var disposal = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var page = await Ok(reviewer, carry, Carry(disposal, approval));
                Check(page.GetProperty("disposal").GetProperty("blockedBy").GetString() == "disposed"
                    && page.GetProperty("disposal").GetProperty("record").GetProperty("id").GetString() == disposal
                    && page.GetProperty("childName").ValueKind == JsonValueKind.Null && !page.TryGetProperty("carriedOut", out _),
                    $"The disposal does not show: {page}");
            }
            await host.ConflictAsync("disposal_reused", reviewer, carry, Carry(disposal, approval, "Another reason"));
            await host.ConflictAsync("disposal_disposed", reviewer, carry, Carry(NewId(), approval));
            await host.ConflictAsync("disposal_disposed", manager, disposals,
                new { id = NewId(), caseId = old, basis = "retention_reached", destructionRequestId = (string?)null, reason = "Again" });

            // The documents and export files are gone; the file another case uses stays.
            Check(!File.Exists(Path.Combine(blobs, "originals", Sha(own))) && File.Exists(Path.Combine(blobs, "originals", Sha(shared)))
                && exportFiles.All(x => !File.Exists(Path.Combine(blobs, "exports", x!))), "The files of the disposal are wrong.");
            Check(await True(admin, $$"""
                SELECT NOT EXISTS (SELECT 1 FROM event WHERE case_id='{{old}}')
                    AND NOT EXISTS (SELECT 1 FROM amendment_request WHERE case_id='{{old}}')
                    AND NOT EXISTS (SELECT 1 FROM blob WHERE id='M27-DC-OWN') AND EXISTS (SELECT 1 FROM blob WHERE id='M27-DC-SHARED')
                    AND EXISTS (SELECT 1 FROM event WHERE id='M27-DC-EV-OTHER')
                    AND EXISTS (SELECT 1 FROM destruction_request WHERE case_id='{{old}}')
                    AND EXISTS (SELECT 1 FROM audit_export_receipt WHERE case_id='{{old}}')
                    AND (SELECT display_name IS NULL AND birth_date IS NULL FROM person WHERE id='{{old}}-CHILD')
                    AND (SELECT ei_number IS NULL FROM "case" WHERE id='{{old}}')
                    AND (SELECT display_name FROM person WHERE id='{{other}}-CHILD')='Otto Other'
                    AND (SELECT removed_rows FROM disposal_record WHERE id='{{disposal}}')=(SELECT count(*) FROM disposal_removed_row
                        WHERE disposal_id='{{disposal}}')
                    AND EXISTS (SELECT 1 FROM disposal_removed_row WHERE disposal_id='{{disposal}}' AND table_name='event'
                        AND row_key=jsonb_build_object('agency_id','AGY-A','id','M27-DC-EV-OWN'))
                    AND (SELECT count(*) FROM audit_event WHERE target_id='{{old}}')={{kept}}+1
                """), "The database after the disposal is wrong.");

            // The history still refuses every other change.
            foreach (var change in new[] { "DELETE FROM event WHERE id='M27-DC-EV-OTHER'", "DELETE FROM disposal_record",
                "SELECT set_config('eisc.disposing','on',false); DELETE FROM legal_hold", "UPDATE disposal_removed_row SET row_sha256=row_sha256" })
                await Reject<PostgresException>(() => Execute(admin, change));
            await Execute(admin, "SELECT set_config('eisc.disposing','',false)");

            // The register names the disposal. A database that does not hold it, as after a restore of an older backup,
            // lists it as outstanding.
            var lines = (await File.ReadAllLinesAsync(register)).Where(x => x.Length > 0).ToArray();
            Check(lines.Length == 1 && lines[0].Contains(disposal) && !lines[0].Contains("Oldfield"), "The register is wrong.");
            var list = await Ok(manager, disposals);
            Check(list.GetProperty("outstanding").GetArrayLength() == 0
                && list.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("caseId").GetString() == old)
                    .GetProperty("record").GetProperty("id").GetString() == disposal, $"The disposal list is wrong: {list}");
            await File.AppendAllTextAsync(register, JsonSerializer.Serialize(new { id = NewId(), agencyId = Agency, caseId = twin, at = "2027-01-01T00:00:00Z", files = Array.Empty<object>() }) + "\n");
            var outstanding = (await Ok(manager, disposals)).GetProperty("outstanding");
            Check(outstanding.GetArrayLength() == 1 && outstanding[0].GetProperty("caseId").GetString() == twin, $"Nothing is outstanding: {outstanding}");

            // The reviewer export of the disposed case holds the disposal and the hashes.
            var again = await exports.WriteAsync(new(Agency, reviewer, old, "M27-DC-EXPORT-AFTER", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, old, again.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(records, "disposal_record").Length == 1 && SectionIds(records, "disposal_removed_row").Length > 3
                && SectionIds(records, "event").Length == 0, "The export after the disposal is wrong.");

            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','disposal_record','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_disposal_carry_out(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_disposal_remove(text,text,text)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_disposal_carry_out(text,text,jsonb)','EXECUTE')
                """), "Unexpected privileges.");
            await Execute(admin, "SELECT set_config('eisc.m27_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m27_saved_agency'),false)");
            Console.WriteLine("M27_DISPOSAL_CARRY_OUT_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
            if (File.Exists(register)) File.Delete(register);
        }
    }
}
