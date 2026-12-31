using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Every document of an evaluation packet goes from filing to a decision by another person, in the
    // browser. A corrected report starts again without a decision.
    private static async Task VerifyM22PacketAsync(NpgsqlConnection admin, string password)
    {
        const string evaluator = "M22-PACK-EVAL", other = "M22-PACK-OTHER", reviewer = "M22-PACK-REVIEW", second = "M22-PACK-SECOND",
            twin = "M22-PACK-TWIN", administrator = "M22-PACK-ADMIN", coordinator = "M22-PACK-COORD", formerCoordinator = "M22-PACK-FORMER", caseId = "M22-PACK-CASE",
            offlineCase = "M22-PACK-OFFLINE";
        string login = "eisc_m22_filer_" + Guid.NewGuid().ToString("N")[..12], reviewLogin = "eisc_m22_review_" + Guid.NewGuid().ToString("N")[..12];
        string root = $"/api/workspace/cases/{caseId}/packet", documents = root + "/documents", requirements = root + "/requirements",
            access = $"/api/admin/cases/{caseId}/assignments";
        string[] consentKinds = ["mde_signed_evaluation_consent", "mde_telehealth_consent", "mde_family_assessment", "screening_consent"];
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m22-packet-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        static byte[] Pdf(string text) => [.. "%PDF-1.7\nM22 "u8, .. System.Text.Encoding.UTF8.GetBytes(text)];

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(evaluator, "evaluator"), (other, "evaluator"), (reviewer, "supervisor"), (second, "supervisor"),
                    (twin, "supervisor"), (administrator, "admin"), (coordinator, "coordinator"), (formerCoordinator, "coordinator")],
                () => Execute(admin, $$"""
                    -- The evaluator holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{evaluator}}') WHERE id='{{twin}}';
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',v.id,'ei_number',v.id,
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{caseId}}'),('{{offlineCase}}')) v(id) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope||'-'||case_id,case_id,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{evaluator}}','{{caseId}}','evaluator','evaluation'),('{{evaluator}}','{{offlineCase}}','evaluator','evaluation'),
                        ('{{reviewer}}','{{caseId}}','supervisor','documents_review'),('{{reviewer}}','{{offlineCase}}','supervisor','documents_review'),
                        ('{{second}}','{{caseId}}','supervisor','documents_review'),('{{second}}','{{caseId}}','supervisor','consents'),
                        ('{{twin}}','{{caseId}}','supervisor','documents_review'),('{{twin}}','{{caseId}}','supervisor','consents'),
                        ('{{twin}}','{{offlineCase}}','supervisor','documents_review'),
                        ('{{coordinator}}','{{caseId}}','coordinator','events'),('{{formerCoordinator}}','{{caseId}}','coordinator','events'),('{{reviewer}}','{{caseId}}','supervisor','audit_export'))
                        a(account,case_id,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Bad(string actor, string path, object body, string message) => host.ExpectAsync(HttpStatusCode.BadRequest, actor, path, body, message);
            static MultipartFormDataContent Form(string text, string id, string kind, string? previousId = null)
            {
                var file = new ByteArrayContent(Pdf(text));
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                return new()
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, previousId }, ApiJson)), "details" },
                    { file, "file", "document" }
                };
            }
            async Task<string> File(string kind, string text, string? previousId = null, string actor = evaluator)
            {
                var id = NewId();
                await Ok(actor, documents, Form(text, id, kind, previousId));
                return id;
            }
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentDisposition?.DispositionType == "attachment",
                    $"{actor} could not open the original: {response.StatusCode}");
            }
            string Review(string id) => $"{documents}/{id}/reviews";
            static object Decide(string decision, string reason = "Compared with the synthetic original") => new { decision, reason };
            async Task<JsonElement> Item(string actor, string kind) => (await Ok(actor, root)).GetProperty("items").EnumerateArray()
                .Single(x => x.GetProperty("kind").GetString() == kind);
            async Task<JsonElement> Document(string actor, string kind, string id) => (await Item(actor, kind)).GetProperty("documents")
                .EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            async Task Verify(string actor, string id)
            {
                await Open(actor, id);
                await Ok(actor, Review(id), Decide("verified"));
            }
            static string? Status(JsonElement document) => document.GetProperty("status").GetString();
            async Task<long> Waiting(string actor) => (await Ok(actor, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray()
                .Single(x => x.GetProperty("caseId").GetString() == caseId).GetProperty("packet").GetInt64();

            // Only the evaluators, the assigned coordinator and the supervisors of this case.
            Check((await host.SendAsync("", root)).Status == HttpStatusCode.Unauthorized, "The packet is public.");
            foreach (var stranger in new[] { other, formerCoordinator })
            {
                await Forbidden(stranger, root);
                await Forbidden(stranger, documents, Form("x", NewId(), "mde_report"));
            }
            foreach (var supervisor in new[] { reviewer, twin }) await Forbidden(supervisor, documents, Form("x", NewId(), "mde_report"));
            using (var unprotected = await host.RequestAsync(evaluator, documents, Form("x", NewId(), "mde_report"), protect: false))
                Check(unprotected.StatusCode == HttpStatusCode.Forbidden, "An unprotected upload was accepted.");
            await Bad(evaluator, documents, Form("x", NewId(), "progress_report"), "Another kind of document was accepted");
            await Bad(evaluator, documents, Form("x", "bad", "mde_report"), "A bad ID was accepted");
            Check(!Directory.Exists(Path.Combine(blobs, "originals")) || Directory.GetFiles(Path.Combine(blobs, "originals")).Length == 0,
                "A refused upload was stored.");

            // Consent documents need consent access, which an administrator grants to the evaluator too.
            foreach (var kind in consentKinds)
            {
                var hidden = await Item(evaluator, kind);
                Check(hidden.GetProperty("restricted").GetBoolean() && !hidden.GetProperty("canFile").GetBoolean(), $"{kind} is not restricted.");
                await Forbidden(evaluator, documents, Form("consent", NewId(), kind));
            }
            var granted = await Ok(administrator, access, new { id = NewId(), scope = "consents", accountId = evaluator });
            Check(granted.GetProperty("assignments").EnumerateArray().Any(x => x.GetProperty("accountId").GetString() == evaluator &&
                x.GetProperty("scope").GetString() == "consents"), $"The evaluator has no consent access: {granted}");

            // A report is filed once, also when the answer was lost, and the same file is not filed twice.
            string report = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(evaluator, documents, Form("report", report, "mde_report"));
            await host.ConflictAsync("document_save_reused", evaluator, documents, Form("another report", report, "mde_report"));
            await host.ConflictAsync("packet_file_known", evaluator, documents, Form("report", NewId(), "mde_summary"));
            await host.ConflictAsync("packet_current_exists", evaluator, documents, Form("another report", NewId(), "mde_report"));
            await host.ConflictAsync("packet_not_replaceable", evaluator, documents, Form("another report", NewId(), "mde_report", report));
            Check(await Count(admin, $"SELECT count(*) FROM mde_packet_intake WHERE case_id='{caseId}'") == 1 &&
                Directory.GetFiles(Path.Combine(blobs, "originals")).Length == 1, "An upload was stored twice or a refused one was kept.");

            // Another person decides, after opening the original. A second account does not help.
            var shown = await Document(reviewer, "mde_report", report);
            Check(Status(shown) == "waiting" && shown.GetProperty("canReview").GetBoolean() && !shown.GetProperty("openedByMe").GetBoolean() &&
                await Waiting(reviewer) == 1, $"Unexpected report: {shown}");
            await host.ConflictAsync("document_not_opened", reviewer, Review(report), Decide("verified"));
            await Open(evaluator, report);
            await Open(twin, report);
            Check(!(await Document(twin, "mde_report", report)).GetProperty("canReview").GetBoolean(), "The filer's second account is offered a decision.");
            foreach (var actor in new[] { evaluator, twin, coordinator, other }) await Forbidden(actor, Review(report), Decide("verified"));
            using (var hidden = await host.RequestAsync(evaluator, $"/api/workspace/cases/{offlineCase}/packet/documents/{report}/original"))
                Check(hidden.StatusCode == HttpStatusCode.Forbidden, "Another case served this original.");
            await Open(reviewer, report);
            await Bad(reviewer, Review(report), Decide("verified", "short"), "No reason was needed");
            await Bad(reviewer, Review(report), Decide("accepted"), "Another decision was accepted");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, Review(report), Decide("verified"));
            await Open(second, report);
            await host.ConflictAsync("packet_decided", second, Review(report), Decide("rejected"));

            // A corrected version replaces the report and needs its own review.
            var corrected = await File("mde_report", "corrected report", report);
            var versions = (await Item(reviewer, "mde_report")).GetProperty("documents").EnumerateArray().ToArray();
            Check(versions.Length == 2 && versions[0].GetProperty("id").GetString() == corrected && Status(versions[0]) == "waiting" &&
                !versions[0].GetProperty("openedByMe").GetBoolean() && Status(versions[1]) == "replaced" &&
                versions[1].GetProperty("review").GetProperty("by").GetString() == reviewer, "The new version inherits the old decision.");
            await host.ConflictAsync("document_not_opened", reviewer, Review(corrected), Decide("verified"));
            await Verify(reviewer, corrected);

            // The conditional documents are decided on the verified checklist, and again when it changes.
            object Need(string kind, string checklist, int version = 0, string decision = "not_applicable", string? id = null) =>
                new { id = id ?? NewId(), kind, version, checklistId = checklist, decision, reason = "The synthetic checklist says so" };
            var checklist = await File("mde_submission_checklist", "checklist");
            await Open(reviewer, checklist);
            await host.ConflictAsync("packet_checklist_unverified", reviewer, requirements, Need("mde_delay_documentation", checklist));
            await Verify(second, checklist);
            Check((await Ok(reviewer, root)).GetProperty("checklistId").GetString() == checklist, "The verified checklist is not offered.");
            foreach (var actor in new[] { evaluator, twin, other }) await Forbidden(actor, requirements, Need("mde_delay_documentation", checklist));
            await Forbidden(reviewer, requirements, Need("mde_telehealth_consent", checklist));
            await Bad(reviewer, requirements, Need("mde_report", checklist), "A required document became optional");
            var answer = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, requirements, Need("mde_delay_documentation", checklist, id: answer));
            await host.ConflictAsync("document_save_reused", reviewer, requirements, Need("mde_delay_documentation", checklist, decision: "required", id: answer));
            await host.ConflictAsync("packet_requirement_changed", second, requirements, Need("mde_delay_documentation", checklist));
            await Ok(second, requirements, Need("mde_outside_evaluation", checklist, decision: "required"));
            await Ok(second, requirements, Need("mde_telehealth_consent", checklist));
            await Ok(second, requirements, Need("mde_family_assessment", checklist, decision: "required"));
            var newer = await File("mde_submission_checklist", "newer checklist", checklist);
            var requirement = (await Item(reviewer, "mde_delay_documentation")).GetProperty("requirement");
            Check(requirement.GetProperty("decision").GetString() == "not_applicable" && !requirement.GetProperty("current").GetBoolean(),
                $"A replaced checklist still decides: {requirement}");
            await Verify(second, newer);
            await host.ConflictAsync("packet_checklist_unopened", reviewer, requirements, Need("mde_delay_documentation", newer, 1));
            await Open(reviewer, newer);
            await Ok(reviewer, requirements, Need("mde_delay_documentation", newer, 1));
            foreach (var (kind, decision) in new[] { ("mde_outside_evaluation", "required"), ("mde_telehealth_consent", "not_applicable"), ("mde_family_assessment", "required") })
                await Ok(second, requirements, Need(kind, newer, 1, decision));

            // Every other document goes the same way. The first supervisor cannot see or decide consent documents.
            foreach (var kind in new[] { "mde_signed_evaluation_consent", "mde_eihub_summary", "signed_health_evidence", "mde_summary",
                "mde_outside_evaluation", "mde_family_assessment", "evaluation_team_plan", "evaluation_access_plan" })
            {
                // The coordinator files as well, and the consent documents only with consent access.
                if (kind == "mde_signed_evaluation_consent")
                {
                    await Forbidden(coordinator, documents, Form(kind, NewId(), kind));
                    await Ok(administrator, access, new { id = NewId(), scope = "consents", accountId = coordinator });
                }
                var id = await File(kind, kind, actor: kind is "mde_signed_evaluation_consent" or "mde_eihub_summary" ? coordinator : evaluator);
                if (kind == "mde_eihub_summary")
                {
                    await Open(coordinator, id);
                    await Forbidden(coordinator, Review(id), Decide("verified"));
                    Check((await Ok(coordinator, root)).GetProperty("files").GetBoolean() && (await Item(coordinator, "mde_summary")).GetProperty("canFile").GetBoolean(),
                        "The coordinator is not offered to file.");
                }
                if (consentKinds.Contains(kind))
                {
                    Check((await Item(reviewer, kind)) is var closed && closed.GetProperty("restricted").GetBoolean() &&
                        closed.GetProperty("documents").GetArrayLength() == 0 && await Waiting(reviewer) == 0 && await Waiting(second) == 1,
                        $"{kind} is visible without consent access.");
                    using var refused = await host.RequestAsync(reviewer, $"{documents}/{id}/original");
                    Check(refused.StatusCode == HttpStatusCode.Forbidden, $"{kind} opened without consent access.");
                    await Forbidden(reviewer, Review(id), Decide("verified"));
                }
                await Verify(second, id);
            }
            var evaluation = await Ok(evaluator, $"/api/workspace/cases/{caseId}/evaluation");
            Check(evaluation.GetProperty("baseItemsVerified").GetBoolean() && evaluation.GetProperty("conditionalRequirementsResolved").GetBoolean() &&
                !evaluation.GetProperty("submissionAuthorized").GetBoolean() &&
                await Count(admin, $"SELECT count(*) FROM service WHERE case_id='{caseId}'") == 0, "The filed packet is not complete.");

            // A rejected document holds nothing and can be replaced. A verified one stops counting when its reviewer loses the case.
            async Task<string?> Delay() => (await Ok(evaluator, $"/api/workspace/cases/{caseId}/evaluation")).GetProperty("conditionalItems").EnumerateArray()
                .Single(x => x.GetProperty("kind").GetString() == "mde_delay_documentation").GetProperty("status").GetString();
            var delay = await File("mde_delay_documentation", "delay");
            Check(await Delay() == "review_required", "A document that is not needed goes unnoticed.");
            await Open(reviewer, delay);
            await Ok(reviewer, Review(delay), Decide("rejected"));
            Check(await Delay() == "not_applicable", "A rejected document still holds the packet.");
            async Task<string?> Pathway() => (await Ok(evaluator, $"/api/workspace/cases/{caseId}/evaluation")).GetProperty("pathway").GetProperty("status").GetString();
            var screening = await File("screening_plan", "screening");
            Check(await Pathway() == "conflicting", "A second way to evaluate does not hold the packet.");
            await Open(reviewer, screening);
            await Ok(reviewer, Review(screening), Decide("rejected"));
            Check(Status(await Document(evaluator, "screening_plan", screening)) == "rejected" && await Pathway() == "mde",
                "A document that was filed by mistake still holds the packet.");
            await File("screening_plan", "screening again", screening);
            Check((await Document(evaluator, "mde_report", corrected)).GetProperty("reviewerCurrent").GetBoolean(), "The reviewer is not current.");
            await Execute(admin, $"UPDATE assignment SET \"end\"=now() WHERE id='{reviewer}-documents_review-{caseId}'");
            Check(!(await Document(evaluator, "mde_report", corrected)).GetProperty("reviewerCurrent").GetBoolean(), "A lost assignment is not shown.");
            await Forbidden(reviewer, root);
            await Execute(admin, $"UPDATE assignment SET \"end\"=NULL WHERE id='{reviewer}-documents_review-{caseId}'");

            // A changed file is never served, and that attempt is not an opening.
            var openings = await Count(admin, "SELECT count(*) FROM mde_packet_opening");
            var address = LocalBlobStore.Describe("originals", Pdf("corrected report"));
            var stored = Path.Combine(blobs, "originals", address.Sha256);
            await System.IO.File.WriteAllBytesAsync(stored, Pdf("c0rrected report"));
            await host.ConflictAsync("document_integrity_blocked", reviewer, $"{documents}/{corrected}/original", null);
            await System.IO.File.WriteAllBytesAsync(stored, Pdf("corrected report"));
            Check(await Count(admin, "SELECT count(*) FROM mde_packet_opening") == openings, "A blocked file counts as opened.");

            // The offline commands keep working, and compare persons too.
            foreach (var (name, actor) in new[] { (login, evaluator), (reviewLogin, reviewer) })
            {
                var secret = LocalCredentialCrypto.NewToken();
                await Execute(admin, $"""
                    CREATE ROLE {name} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
                    GRANT eisc_packet_operator TO {name};
                    INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{name}','AGY-A','{actor}');
                    """);
                await using var connection = new NpgsqlConnection(Connection(name, secret));
                await connection.OpenAsync();
                var (_, hash, length) = LocalBlobStore.Describe("originals", Pdf("offline checklist"));
                var offline = new string('a', 32);
                if (actor == evaluator)
                    Check(await Scalar(connection, $"SELECT eisc_mde_packet_receive('{offlineCase}','mde_submission_checklist','{offline}',NULL,'{hash}',{length},'application/pdf')")
                        is string, "The offline intake failed.");
                else
                {
                    var decide = $"SELECT eisc_mde_packet_decide('{offlineCase}','mde_submission_checklist','{offline}','{hash}','verified','Compared with the original')";
                    await Execute(admin, $"UPDATE mde_packet_principal SET actor_id='{twin}' WHERE login_name='{name}'");
                    await Reject<PostgresException>(() => Scalar(connection, decide));
                    await Execute(admin, $"UPDATE mde_packet_principal SET actor_id='{actor}' WHERE login_name='{name}'");
                    Check(await Scalar(connection, decide) is "verified" &&
                        await Scalar(connection, $"SELECT eisc_mde_packet_applicability('{offlineCase}','mde_delay_documentation','{NewId()}',0,'{offline}','{hash}','required','The checklist says so')")
                        is "required", "The offline review failed.");
                    await Reject<PostgresException>(() => Scalar(connection, $"SELECT eisc_packet_read('{reviewer}','{offlineCase}')"));
                }
                await Execute(admin, $"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{name}'; ALTER ROLE {name} NOLOGIN;");
            }

            // The reviewer export holds who opened what. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M22-PACKET", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, table) in new[] { ("evaluation_packet_opening", "mde_packet_opening"), ("evaluation_packet_document", "mde_packet_intake"),
                ("evaluation_packet_requirement", "mde_packet_applicability") })
                Check(SectionIds(records, section).Length > 0 && SectionIds(records, section).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {section}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            Check(!(await Ok(evaluator, root)).GetProperty("isOpen").GetBoolean() && !(await Item(evaluator, "screening_report")).GetProperty("canFile").GetBoolean(),
                "A closed case offers filing.");
            await host.ConflictAsync("document_case_closed", evaluator, documents, Form("late", NewId(), "screening_report"));
            await host.ConflictAsync("document_case_closed", second, requirements, Need("mde_delay_documentation", newer, 2));
            await Open(second, corrected);

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','mde_packet_opening','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator','mde_packet_opening','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_runtime','mde_packet_intake','INSERT')
                    AND (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='mde_packet_opening'::regclass)
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_(packet|mde_packet)_' AND p.prorettype<>'trigger'::regtype
                        AND (has_function_privilege('public',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>(p.prosecdef AND p.proname LIKE 'eisc\_packet\_%')
                          OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')<>(p.prosecdef AND p.proname LIKE 'eisc\_mde\_packet\_%')))
                    AND (SELECT count(*) FROM audit_event WHERE action='mde_document_opened')=(SELECT count(*) FROM mde_packet_opening)
                """), "Unexpected packet privileges or audit history.");
            foreach (var change in new[] { "UPDATE mde_packet_opening SET created_at=created_at", "DELETE FROM mde_packet_opening", "TRUNCATE mde_packet_opening" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M22_PACKET_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
