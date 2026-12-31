using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // The two-day assignment check, and the insurance and notices of a family.
    private static async Task VerifyM20AssignmentCheckAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M20-CHK-COORD", other = "M20-CHK-OTHER", reviewer = "M20-CHK-REVIEW", lead = "M20-CHK-LEAD",
            verifier = "M20-CHK-VERIFY", stranger = "M20-CHK-STRANGER", proposer = "M20-CHK-PROPOSE", caseId = "M20-CHK-CASE", child = "M20-CHK-CHILD";
        const string queue = "/api/workspace/supervision/assignment-checks";
        var root = $"/api/workspace/cases/{caseId}";
        string family = root + "/family", records = family + "/records", checks = family + "/assignment-checks";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m20-check-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (lead, "supervisor"),
                    (verifier, "supervisor"), (stranger, "supervisor"), (proposer, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Synthetic','2025-06-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number',NULL,
                        'referral_date',current_date-1,'assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','audit_export'),('{{lead}}','supervisor','coordination_assignment')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Invalid(string path, object body) => host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, path, body, "An invalid entry was accepted");
            async Task<JsonElement> Assignment(string actor = coordinator) => (await Ok(actor, family)).GetProperty("assignment");
            async Task<string> State() => (await Assignment()).GetProperty("state").GetString()!;
            async Task<string?> Status() => (await Assignment()).GetProperty("status").GetString();
            async Task<string?> CasePage() => (await Ok(coordinator, root + "/coordinator?asOf=2099-01-01T00:00:00Z&businessDate=2026-12-30"))
                .GetProperty("assignmentCheck").GetString();
            async Task<JsonElement[]> Queue(string actor) => [.. (await Ok(actor, queue)).GetProperty("cases").EnumerateArray()
                .Where(x => x.GetProperty("caseId").GetString() == caseId)];
            object Check_(string id, string outcome, string state, string? note = null) => new { id, outcome, state, note };
            var today = DateOnly.Parse((await Ok(coordinator, family)).GetProperty("today").GetString()!);
            string Day(int offset) => today.AddDays(offset).ToString("yyyy-MM-dd");
            Task Referred(int offset) => Execute(admin, $"""UPDATE "case" SET referral_date='{Day(offset)}' WHERE id='{caseId}'""");
            async Task<string> Save(string kind, object? details, string change = "new", string? subject = null, string? expects = null, int day = -1)
            {
                var id = NewId();
                for (var attempt = 0; attempt < 2; attempt++)
                    await Ok(coordinator, records, new { id, kind, subject, change, expects, validFrom = Day(day), source = "Mother, by phone", details });
                return id;
            }

            // Without an approved value the queue says so, and nobody is late.
            Check((await Ok(lead, queue)).GetProperty("policyMissing").GetBoolean() && (await Queue(lead)).Length == 0 &&
                await Status() == "no_deadline" && await CasePage() is null, "A missing policy value is not reported.");
            await Forbidden(coordinator, queue);

            // The value is approved like every other deadline.
            const string values = "/api/workspace/policy-values/proposals";
            var proposal = NewId();
            await Ok(proposer, values, new
            {
                id = proposal, ruleId = "M20-ASSIGNMENT", activity = "assignment_check", source = "Synthetic procedure", section = "Section 1",
                effectiveFrom = Day(-60), effectiveTo = (string?)null, basis = "invented", value = new { calendar_days = 2, anchor_is_day_one = false }
            });
            Check(await Status() == "no_deadline", "A proposal took effect.");
            await Ok(lead, $"{values}/{proposal}/decision", new { decision = "approved", reason = "Checked against the synthetic source" });
            Check(!(await Ok(lead, queue)).GetProperty("policyMissing").GetBoolean(), "The approved value is not used.");

            // Two days after the referral it is not late. One day later it is, and the supervisors who need to know see it.
            await Referred(-2);
            var first = await Assignment();
            Check(first.GetProperty("status").GetString() == "waiting" && first.GetProperty("dueOn").GetString() == Day(0) &&
                (await Queue(lead)).Length == 0 && (await Ok(lead, queue)).GetProperty("waiting").GetInt32() == 1 &&
                await CasePage() == "waiting", $"Unexpected check: {first}");
            await Referred(-3);
            var late = (await Queue(lead)).Single();
            Check(late.GetProperty("late").GetBoolean() && late.GetProperty("dueOn").GetString() == Day(-1) && late.GetProperty("canOpen").GetBoolean() &&
                late.GetProperty("coordinatorId").GetString() == coordinator && await Status() == "late" && await CasePage() == "late", "The late check is not shown.");
            Check((await Queue(stranger)).Length == 0 && (await Queue(verifier)).Length == 0, "A supervisor of another case sees it.");
            await Execute(admin, $"""
                INSERT INTO referral_admission_evidence(agency_id,id,case_id,child_id,coordinator_id,reviewer_id,referral_date,blob_id,created_by,created_at)
                VALUES('AGY-A','M20-CHK-EVIDENCE','{caseId}','{child}','{coordinator}','{verifier}','{Day(-3)}','BLOB-PLAN','{verifier}',now())
                """);
            Check(!(await Queue(verifier)).Single().GetProperty("canOpen").GetBoolean(), "The supervisor who verified the referral does not see it.");

            // Only the coordinator of the case checks, and only when everything is there.
            var state = await State();
            foreach (var actor in new[] { other, reviewer, lead }) await Forbidden(actor, checks, Check_(NewId(), "confirmed", state));
            await Invalid(checks, Check_(NewId(), "problem", state));
            await Invalid(checks, Check_(NewId(), "problem", state, "short"));
            await Invalid(checks, Check_(NewId(), "maybe", state));
            await Invalid(checks, Check_("no-id", "confirmed", state));
            Check(string.Join(',', (await Assignment()).GetProperty("missing").EnumerateArray().Select(x => x.GetString())) ==
                "eiNumber,address,caregiver,language", "The missing facts are wrong.");
            await host.ConflictAsync("assignment_incomplete", coordinator, checks, Check_(NewId(), "confirmed", state));
            var problem = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await Ok(coordinator, checks, Check_(problem, "problem", state, "The EI number is missing on the referral"));
            await host.ConflictAsync("assignment_save_reused", coordinator, checks, Check_(problem, "problem", state, "Another synthetic problem text"));
            Check((await Queue(lead)).Single().GetProperty("note").GetString() == "The EI number is missing on the referral" &&
                await Status() == "problem", "The problem is not shown.");
            await Referred(-1);
            Check((await Queue(lead)).Single() is var early && !early.GetProperty("late").GetBoolean(), "A problem must show before the deadline.");
            await Referred(-3);

            await Save("address", new { street = "1 Test Street", city = "Brooklyn", state = "NY", postalCode = "11201" });
            var caregiver = await Save("caregiver", new { name = "Avery Synthetic", relationship = "parent", interpreter = "not_needed" });
            await Save("language", new { language = "Spanish" });
            await Execute(admin, $"""UPDATE "case" SET ei_number='M20-CHK-100' WHERE id='{caseId}'""");
            await host.ConflictAsync("assignment_facts_changed", coordinator, checks, Check_(NewId(), "confirmed", state));
            state = await State();
            var confirmed = NewId();
            var saves = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => host.SendAsync(coordinator, checks, Check_(confirmed, "confirmed", state))));
            Check(saves.All(x => x.Status == HttpStatusCode.OK), "The check was not saved.");
            await host.ConflictAsync("assignment_checked", coordinator, checks, Check_(NewId(), "confirmed", await State()));
            Check((await Queue(lead)).Length == 0 && (await Queue(verifier)).Length == 0 && await Status() == "done" && await CasePage() is null &&
                (await Assignment(reviewer)).GetProperty("last").GetProperty("by").GetString() == coordinator, "The finished check is still open.");
            Check(await True(admin, $"""
                SELECT count(*)=2 AND bool_or(outcome='confirmed' AND due_on='{Day(-1)}' AND policy_id='M20-ASSIGNMENT' AND policy_version=1
                    AND facts->>'eiNumber'='M20-CHK-100' AND facts->'address'->>'street'='1 Test Street'
                    AND facts->'caregivers'->0->>'name'='Avery Synthetic' AND facts->>'coordinatorId'='{coordinator}')
                FROM case_assignment_check WHERE case_id='{caseId}'
                """), "The check does not keep what was confirmed.");

            // Insurance and notices follow the rules of the family record.
            foreach (var bad in new (string Kind, object Details)[]
                {
                    ("insurance", new { coverage = "commercial" }), ("insurance", new { coverage = "none", insurer = "Synthetic Health" }),
                    ("insurance", new { coverage = "free" }), ("insurance", new { insurer = "Synthetic Health" }),
                    ("notice", new { notice = "family_rights", method = "in_person" }), ("notice", new { notice = "other", method = "mail", recipient = "Avery Synthetic" }),
                    ("notice", new { notice = "family_rights", method = "pigeon", recipient = "Avery Synthetic" })
                })
                await Invalid(records, new { id = NewId(), kind = bad.Kind, change = "new", validFrom = Day(-1), source = "Mother", details = bad.Details });
            var plan = await Save("insurance", new { coverage = "commercial", insurer = "Synthetic Health", memberNumber = "SYN-1", holder = "Avery Synthetic" });
            await Save("insurance", new { coverage = "medicaid", memberNumber = "SYN-2" });
            await Save("insurance", null, "end", plan, plan, 0);
            object Notice(string method) => new { notice = "family_rights", method, recipient = "Avery Synthetic" };
            var notice = await Save("notice", Notice("mail"));
            await Save("notice", Notice("in_person"), "correction", notice, notice);
            var latest = (await Ok(coordinator, family)).GetProperty("records").EnumerateArray()
                .Where(x => x.GetProperty("kind").GetString() is "insurance" or "notice" && x.GetProperty("current").GetBoolean()).ToArray();
            Check(latest.Length == 3 && latest.Count(x => x.GetProperty("change").GetString() == "end") == 1 &&
                latest.Single(x => x.GetProperty("kind").GetString() == "notice").GetProperty("details").GetProperty("method").GetString() == "in_person",
                "The insurance or notices are wrong.");
            foreach (var change in new[] { "new", "end" })
                await Invalid(records, new { id = NewId(), kind = "notice", subject = notice, change, expects = notice, validFrom = Day(0), source = "Mother",
                    details = change == "new" ? Notice("mail") : null });
            await host.ExpectAsync(HttpStatusCode.Forbidden, coordinator, records, new { id = NewId(), kind = "insurance", subject = caregiver, change = "new",
                expects = caregiver, validFrom = Day(0), source = "Mother", details = new { coverage = "none" } }, "A caregiver became an insurance");

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M20-CHECK", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "assignment_check").Order().SequenceEqual(new[] { problem, confirmed }.Order()) &&
                SectionIds(exported, "family_record").Contains(notice) && SectionIds(exported, "policy_proposal").Contains(proposal),
                "The export misses the check, the notices or the approval of the deadline.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, checks, Check_(NewId(), "confirmed", state));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain() AND c.relrowsecurity AND c.relforcerowsecurity
                    AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE (p.proname LIKE 'eisc\_family\_%' OR p.proname LIKE 'eisc\_assignment\_check%')
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                FROM pg_class c WHERE c.oid='case_assignment_check'::regclass
                """), "Unexpected privileges or audit history.");
            foreach (var change in new[] { "UPDATE case_assignment_check SET created_at=created_at", "DELETE FROM case_assignment_check", "TRUNCATE case_assignment_check" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M20_ASSIGNMENT_CHECK_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
