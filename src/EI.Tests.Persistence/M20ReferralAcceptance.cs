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
    // One person enters a referral, another verifies who the child is, and the
    // named coordinator admits it. A disputed identity never becomes a case.
    private static async Task VerifyM20ReferralsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M20-COORD-A", other = "M20-COORD-B", reviewer = "M20-REVIEW-A", second = "M20-REVIEW-B",
            twin = "M20-TWIN", biller = "M20-BILLER", referrals = "/api/workspace/referrals";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m20-referral-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        static byte[] Pdf(string text) => [.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(text)];
        static MultipartFormDataContent Form(object details, byte[] bytes)
        {
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return new()
            {
                { new StringContent(JsonSerializer.Serialize(details, ApiJson)), "details" }, { file, "file", "document" }
            };
        }

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"),
                    (twin, "supervisor"), (biller, "biller")],
                () => Execute(admin, $"""
                    -- The first coordinator also has a supervisor account.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{coordinator}') WHERE id='{twin}';
                    """), blobs);

            async Task<JsonElement> List(string actor) =>
                await host.ExpectAsync(HttpStatusCode.OK, actor, referrals, null, "The referrals are unreadable");
            async Task<JsonElement> Find(string actor, string id) => (await List(actor)).GetProperty("referrals").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id);
            async Task<string> Status(string actor, string id) => (await Find(actor, id)).GetProperty("status").GetString()!;
            object Details(string id, string name, string born, string number, string day) =>
                new { id, childName = name, birthDate = born, eiNumber = number, referralDate = day };
            async Task<string> Enter(string actor, string name, string born, string number, string day = "2026-09-01")
            {
                var id = NewId();
                await host.ExpectAsync(HttpStatusCode.OK, actor, referrals, Form(Details(id, name, born, number, day), Pdf("referral " + id)), "Not entered");
                return id;
            }
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{referrals}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The referral document did not open.");
            }
            async Task<object> Decision(string actor, string id, string decision, string? assignee = null, string? same = null, string[]? different = null) => new
            {
                id = NewId(), state = (await Find(actor, id)).GetProperty("state").GetString(), decision, coordinatorId = assignee,
                sameChildId = same, differentChildIds = different ?? [], finding = "Compared with the synthetic referral"
            };
            async Task Decide(string actor, string id, string decision, string? assignee = null, string? same = null, string[]? different = null) =>
                await host.ExpectAsync(HttpStatusCode.OK, actor, $"{referrals}/{id}/reviews",
                    await Decision(actor, id, decision, assignee, same, different), "Not decided");
            async Task Refused(string code, string actor, string id, string? assignee, string? same = null, string[]? different = null) =>
                await host.ConflictAsync(code, actor, $"{referrals}/{id}/reviews", await Decision(actor, id, "verified", assignee, same, different));
            Task<(HttpStatusCode Status, JsonElement Body)> Admit(string actor, string id) =>
                host.SendAsync(actor, $"{referrals}/{id}/admission", new { });
            async Task Forbidden(string actor, string path, object? body) =>
                await host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, "Expected a refusal");

            var cases = await Count(admin, "SELECT count(*) FROM \"case\"");
            var people = await Count(admin, "SELECT count(*) FROM person");
            Task<long> Cases() => Count(admin, "SELECT count(*) FROM \"case\"");

            // Entry: stored once, checked, and closed to other roles.
            var first = NewId();
            var bytes = Pdf("synthetic referral of Rowan");
            var details = Details(first, "Rowan  Synthetic ", "2024-05-15", " m20-ei-100", "2026-09-01");
            for (var attempt = 0; attempt < 2; attempt++)
                await host.ExpectAsync(HttpStatusCode.OK, coordinator, referrals, Form(details, bytes), "Not entered");
            Check(await Count(admin, "SELECT count(*) FROM referral_entry") == 1, "A repeated entry was stored twice.");
            var entered = await Find(coordinator, first);
            Check(entered.GetProperty("childName").GetString() == "Rowan Synthetic" && entered.GetProperty("eiNumber").GetString() == "M20-EI-100" &&
                entered.GetProperty("status").GetString() == "waiting", $"Unexpected entry: {entered}");
            await host.ConflictAsync("referral_save_reused", coordinator, referrals,
                Form(Details(first, "Rowan Synthetic", "2024-05-16", "M20-EI-100", "2026-09-01"), bytes));
            foreach (var bad in new[]
                {
                    Details(NewId(), "Rowan Synthetic", "2024-05-15", "M20-EI-100", "2099-09-01"),
                    Details(NewId(), "Rowan Synthetic", "2026-09-02", "M20-EI-100", "2026-09-01"),
                    Details(NewId(), " ", "2024-05-15", "M20-EI-100", "2026-09-01"),
                    Details(NewId(), "Rowan Synthetic", "2024-05-15", "no number", "2026-09-01")
                })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, referrals, Form(bad, bytes), "An invalid referral was accepted");
            await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, referrals,
                Form(Details(NewId(), "Rowan Synthetic", "2024-05-15", "M20-EI-100", "2026-09-01"), "plain text"u8.ToArray()), "A text file was accepted");
            await Forbidden(biller, referrals, null);
            await Forbidden(biller, referrals, Form(Details(NewId(), "Rowan Synthetic", "2024-05-15", "M20-EI-100", "2026-09-01"), bytes));
            Check((await List(other)).GetProperty("referrals").GetArrayLength() == 0, "A coordinator sees the referral of another one.");
            await Forbidden(other, $"{referrals}/{first}/original", null);

            // The check: by another person, after opening the document, on what they saw.
            await Refused("referral_not_opened", reviewer, first, coordinator);
            await Open(reviewer, first);
            await Open(twin, first);
            await Forbidden(twin, $"{referrals}/{first}/reviews", await Decision(twin, first, "verified", other));
            await Forbidden(coordinator, $"{referrals}/{first}/reviews", await Decision(reviewer, first, "verified", coordinator));
            var stale = await Decision(reviewer, first, "verified", coordinator);
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, $"{referrals}/{first}/reviews",
                await Decision(reviewer, first, "verified", biller), "Somebody who is not a coordinator was assigned");
            Check((await Admit(coordinator, first)).Status == HttpStatusCode.Forbidden, "An unverified referral was admitted.");
            var decision = await Decision(reviewer, first, "verified", coordinator);
            for (var attempt = 0; attempt < 2; attempt++)
                await host.ExpectAsync(HttpStatusCode.OK, reviewer, $"{referrals}/{first}/reviews", decision, "Not verified");
            await host.ConflictAsync("referral_changed", reviewer, $"{referrals}/{first}/reviews", stale);
            await Refused("referral_already_verified", reviewer, first, coordinator);
            Check(await Count(admin, "SELECT count(*) FROM referral_entry_review") == 1 &&
                await Count(admin, "SELECT count(*) FROM person") == people + 1, "The decision was not recorded exactly once.");

            // Admission: by the named coordinator only, with all deadlines or not at all.
            await Forbidden(other, $"{referrals}/{first}/admission", new { });
            await Forbidden(reviewer, $"{referrals}/{first}/admission", new { });
            await host.ConflictAsync("referral_policy_missing", coordinator, $"{referrals}/{first}/admission", new { });
            Check(await Cases() == cases && await Status(coordinator, first) == "verified", "A refused admission left something behind.");
            await Execute(admin, """
                INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,version,created_by,created_at)
                SELECT 'AGY-A','M20-'||activity,'SYNTHETIC',activity,'SYNTHETIC-NOT-AUTHORITATIVE','fixture','2026-01-01',
                    jsonb_build_object('calendar_days',days,'anchor_is_day_one',true),1,'TEST',clock_timestamp()
                FROM (VALUES ('initial_contact',7),('initial_appointment',30),('mde_packet',30)) p(activity,days)
                WHERE NOT EXISTS (SELECT 1 FROM policy_rule r WHERE r.activity=p.activity
                    AND r.effective_from<='2026-09-01' AND coalesce(r.effective_to,'infinity')>'2026-09-01');
                """);
            var admitted = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Admit(coordinator, first)));
            Check(admitted.All(x => x.Status == HttpStatusCode.OK), $"Not admitted: {string.Join(' ', admitted)}");
            var row = await Find(coordinator, first);
            var caseId = row.GetProperty("caseId").GetString()!;
            Check(row.GetProperty("status").GetString() == "admitted" && await Cases() == cases + 1, "The admission was not recorded exactly once.");
            Check(await True(admin, $"""
                SELECT c.ei_number='M20-EI-100' AND c.assigned_coordinator_id='{coordinator}' AND c.referral_date='2026-09-01' AND c.status='open'
                    AND p.display_name='Rowan Synthetic' AND p.birth_date='2024-05-15'
                    AND (SELECT count(*)=4 AND bool_and(t.owner_id='{coordinator}' AND t.status='open') FROM task t WHERE t.case_id=c.id)
                    AND (SELECT (t.due_at AT TIME ZONE 'America/New_York')::date='2026-10-15' FROM task t
                        WHERE t.case_id=c.id AND t.kind='referral_day_45')
                    AND (SELECT count(*)=3 FROM assignment a WHERE a.case_id=c.id AND a.agency_user_id='{coordinator}')
                FROM "case" c JOIN person p ON p.agency_id=c.agency_id AND p.id=c.child_id WHERE c.id='{caseId}'
                """), "T01: the admitted case is not the referral with its day-45 deadline.");
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, $"/api/workspace/cases/{caseId}/documents", null, "The new case does not open");
            await Refused("referral_admitted", reviewer, first, coordinator);

            // A corrected name replaces the typed one on the page.
            await Execute(admin, $"UPDATE person SET display_name='Rowan Corrected' WHERE id=(SELECT child_id FROM \"case\" WHERE id='{caseId}')");
            Check((await Find(coordinator, first)).GetProperty("childName").GetString() == "Rowan Corrected", "An admitted referral shows the old name.");
            await Execute(admin, $"UPDATE person SET display_name='Rowan Synthetic' WHERE id=(SELECT child_id FROM \"case\" WHERE id='{caseId}')");

            // The same EI number with another birth date is a conflict. Nobody can verify it.
            var conflicting = await Enter(other, "Rowan Synthetic", "2024-05-16", "M20-EI-100", "2026-10-02");
            await Open(reviewer, conflicting);
            var seen = await Find(reviewer, conflicting);
            Check(seen.GetProperty("status").GetString() == "conflict" && seen.GetProperty("matches").GetArrayLength() == 1 &&
                seen.GetProperty("matches")[0].GetProperty("birthDate").GetString() == "2024-05-15", $"The conflict is not shown: {seen}");
            Check((await Find(other, conflicting)).GetProperty("matches").GetArrayLength() == 0, "The coordinator sees another child.");
            await Refused("referral_identity_conflict", reviewer, conflicting, other);
            await Decide(reviewer, conflicting, "hold");
            Check((await Admit(other, conflicting)).Status == HttpStatusCode.Forbidden && await Status(other, conflicting) == "held" &&
                await Cases() == cases + 1 && await Count(admin, "SELECT count(*) FROM person") == people + 1, "The held referral created something.");

            // Two undecided referrals with one number: neither wins by being first.
            var left = await Enter(coordinator, "Ari Synthetic", "2024-01-10", "M20-EI-200");
            var right = await Enter(other, "Bo Synthetic", "2024-02-11", "M20-EI-200");
            await Open(second, left);
            await Open(second, right);
            await Refused("referral_undecided_match", second, left, coordinator);
            await Decide(second, right, "hold");
            await Decide(second, left, "verified", coordinator);
            await Refused("referral_identity_conflict", second, right, other);

            // A namesake born on the same day must be told apart, or recognized.
            var namesake = await Enter(coordinator, "rowan synthetic", "2024-05-15", "M20-EI-300");
            await Open(reviewer, namesake);
            var match = (await Find(reviewer, namesake)).GetProperty("matches")[0].GetProperty("id").GetString()!;
            await Refused("referral_match_undecided", reviewer, namesake, other);
            await Refused("referral_identity_conflict", reviewer, namesake, other, same: match);
            await Decide(reviewer, namesake, "verified", other, different: [match]);
            Check((await Find(other, namesake)).GetProperty("canAdmit").GetBoolean() &&
                (await Find(coordinator, namesake)).GetProperty("canAdmit").GetBoolean() is false, "The wrong coordinator may admit.");

            // Another coordinator can be named until admission. The child stays the same person.
            var before = await Count(admin, "SELECT count(*) FROM person");
            await Decide(reviewer, namesake, "hold");
            Check((await Admit(other, namesake)).Status == HttpStatusCode.Forbidden, "A referral on hold was admitted.");
            await Decide(reviewer, namesake, "verified", coordinator, different: [match]);
            Check((await Admit(other, namesake)).Status == HttpStatusCode.Forbidden &&
                (await Admit(coordinator, namesake)).Status == HttpStatusCode.OK &&
                await Count(admin, "SELECT count(*) FROM person") == before && await Cases() == cases + 2, "The coordinator was not changed cleanly.");

            // A child whose case is closed can return, as the same person.
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            var returning = await Enter(other, "Rowan Synthetic", "2024-05-15", "M20-EI-100", "2026-12-01");
            await Open(second, returning);
            var known = (await Find(second, returning)).GetProperty("matches").EnumerateArray().ToArray();
            var same = known.Single(x => x.GetProperty("eiNumber").GetString() == "M20-EI-100").GetProperty("id").GetString()!;
            var twinChild = known.Single(x => x.GetProperty("eiNumber").GetString() == "M20-EI-300").GetProperty("id").GetString()!;
            await Decide(second, returning, "verified", other, same, [twinChild]);
            Check((await Admit(other, returning)).Status == HttpStatusCode.OK &&
                await Count(admin, "SELECT count(*) FROM person") == before && await Cases() == cases + 3, "The returning child became another person.");

            // A supervisor who enters a referral needs a second supervisor.
            var own = await Enter(reviewer, "Cam Synthetic", "2024-03-12", "M20-EI-400");
            await Open(reviewer, own);
            await Forbidden(reviewer, $"{referrals}/{own}/reviews", await Decision(second, own, "verified", other));

            await Execute(admin, $"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','M20-EXPORT','{(await Find(coordinator, namesake)).GetProperty("caseId").GetString()}','{second}','supervisor','audit_export',
                    now()-interval '1 day','{second}','TEST',now());
                """);
            var exportCase = (await Find(coordinator, namesake)).GetProperty("caseId").GetString()!;
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, second, exportCase, "M20-REFERRAL", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, second, exportCase, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(records, "referral_entry").SequenceEqual([namesake]) && SectionIds(records, "referral_entry_opening").Length == 1 &&
                SectionIds(records, "referral_entry_review").Length == 3 && SectionIds(records, "referral_identity_review").Length > 0 &&
                !JsonSerializer.Serialize(records).Contains(match, StringComparison.Ordinal), "The export lacks the referral, or names another child.");

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM (VALUES ('referral_entry'),('referral_entry_opening'),('referral_entry_review')) t(name)
                        JOIN pg_class c ON c.oid=t.name::regclass
                        WHERE has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                            OR has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                            OR NOT c.relrowsecurity OR NOT c.relforcerowsecurity)
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_referral\_entry\_%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')
                            <>(p.proname IN ('eisc_referral_entry_list','eisc_referral_entry_add','eisc_referral_entry_open',
                                'eisc_referral_entry_decide','eisc_referral_entry_evidence'))))
                    AND (SELECT count(DISTINCT action)=4 FROM audit_event WHERE action IN
                        ('referral_entered','referral_opened','referral_verified','referral_held'))
                """), "Unexpected referral privileges or audit history.");
            foreach (var table in new[] { "referral_entry", "referral_entry_opening", "referral_entry_review" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M20_REFERRALS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
