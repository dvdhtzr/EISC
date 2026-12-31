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
    // The supervisor who verified a document records what it shows: the team, language and access, the
    // family's choice, the five domains, the sources and the team's conclusion. None of it opens a service.
    private static async Task VerifyM22FindingsAsync(NpgsqlConnection admin, string password)
    {
        const string lead = "M22-FIND-LEAD", member = "M22-FIND-MEMBER", unknown = "M22-FIND-NEW", outsider = "M22-FIND-OUT",
            reviewer = "M22-FIND-REVIEW", second = "M22-FIND-SECOND", twin = "M22-FIND-TWIN", coordinator = "M22-FIND-COORD",
            caseId = "M22-FIND-CASE";
        var login = "eisc_m22_findings_" + Guid.NewGuid().ToString("N")[..12];
        string packet = $"/api/workspace/cases/{caseId}/packet/documents", root = $"/api/workspace/cases/{caseId}/findings",
            evaluationPage = $"/api/workspace/cases/{caseId}/evaluation";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m22-findings-" + Guid.NewGuid().ToString("N"));
        const string checkedText = "Compared with the synthetic original";

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(lead, "evaluator"), (member, "evaluator"), (unknown, "evaluator"), (outsider, "evaluator"), (reviewer, "supervisor"),
                    (second, "supervisor"), (twin, "supervisor"), (coordinator, "coordinator")],
                () => Execute(admin, $$"""
                    UPDATE person SET verified_identity=(id<>(SELECT person_id FROM user_account WHERE id='{{unknown}}'))
                    WHERE id IN (SELECT person_id FROM user_account WHERE id IN ('{{lead}}','{{member}}','{{unknown}}'));
                    -- A member of the team holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{member}}') WHERE id='{{twin}}';
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','ei_number','{{caseId}}',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{lead}}','evaluator','evaluation'),('{{lead}}','evaluator','consents'),('{{member}}','evaluator','evaluation'),
                        ('{{unknown}}','evaluator','evaluation'),('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','consents'),
                        ('{{reviewer}}','supervisor','audit_export'),('{{second}}','supervisor','documents_review'),
                        ('{{twin}}','supervisor','documents_review'),('{{coordinator}}','coordinator','events')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Bad(string path, object body, string message) => host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, path, body, message);
            static byte[] Pdf(string text) => [.. "%PDF-1.7\nM22 findings "u8, .. System.Text.Encoding.UTF8.GetBytes(text)];
            async Task<string> File(string kind, string text, string? previousId = null, string? verifiedBy = reviewer)
            {
                var id = Guid.NewGuid().ToString("N");
                var file = new ByteArrayContent(Pdf(text));
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(lead, packet, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, previousId }, ApiJson)), "details" }, { file, "file", "document" }
                });
                if (verifiedBy is not null)
                {
                    using (await host.RequestAsync(verifiedBy, $"{packet}/{id}/original")) { }
                    await Ok(verifiedBy, $"{packet}/{id}/reviews", new { decision = "verified", reason = checkedText });
                }
                return id;
            }
            async Task<JsonElement> Version(string actor, string area, int index = 0) =>
                (await Ok(actor, root)).GetProperty(area).GetProperty("versions")[index];
            async Task<long> Waiting(string actor) => (await Ok(actor, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray()
                .Single(x => x.GetProperty("caseId").GetString() == caseId).GetProperty("findings").GetInt64();

            Check((await host.SendAsync("", root)).Status == HttpStatusCode.Unauthorized, "The findings are public.");
            foreach (var stranger in new[] { outsider, coordinator }) await Forbidden(stranger, root);

            // The team: only current evaluators whose identity is verified, and never the reviewer's own person.
            string plan = await File("evaluation_team_plan", "team plan", verifiedBy: null);
            object Team(string document, string[]? disciplines = null, object[]? members = null, string text = checkedText) => new
            {
                documentId = document,
                disciplines = disciplines ?? ["speech", "psychology"],
                members = members ?? [new { accountId = lead, discipline = "speech", qualification = "Page 1" }, new { accountId = member, discipline = "psychology", qualification = "Page 2" }],
                finding = text
            };
            await Forbidden(reviewer, root + "/team", Team(plan));
            using (await host.RequestAsync(reviewer, $"{packet}/{plan}/original")) { }
            await Ok(reviewer, $"{packet}/{plan}/reviews", new { decision = "verified", reason = checkedText });
            Check(await Waiting(reviewer) == 1 && await Waiting(second) == 0, "The team plan does not wait for its supervisor.");
            foreach (var actor in new[] { lead, second, twin }) await Forbidden(actor, root + "/team", Team(plan));
            Check((await Version(reviewer, "team")).GetProperty("canRecord").GetBoolean() && !(await Version(second, "team")).GetProperty("canRecord").GetBoolean(),
                "The wrong supervisor may record the team.");
            var candidates = (await Ok(reviewer, root)).GetProperty("candidates").EnumerateArray()
                .ToDictionary(x => x.GetProperty("accountId").GetString()!, x => x.GetProperty("problem").GetString());
            Check(candidates.Count == 3 && candidates[lead] is null && candidates[member] is null && candidates[unknown] == "identity", "Unexpected candidates.");
            await Bad(root + "/team", Team(plan, text: "short"), "No reason was needed");
            await host.ConflictAsync("finding_team_incomplete", reviewer, root + "/team", Team(plan, ["speech", "psychology", "audiology"]));
            foreach (var wrong in new[] { unknown, outsider })
                await host.ConflictAsync("finding_member_ineligible", reviewer, root + "/team", Team(plan, ["speech"], [new { accountId = wrong, discipline = "speech", qualification = "Page 1" }]));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, root + "/team", Team(plan));
            await host.ConflictAsync("finding_recorded", reviewer, root + "/team", Team(plan, text: "Another synthetic comparison"));
            Check((await Version(lead, "team")).GetProperty("record") is var team && team.GetProperty("current").GetBoolean() &&
                team.GetProperty("members").GetArrayLength() == 2 && team.GetProperty("by").GetString() == reviewer, $"Unexpected team: {team}");

            // Language and access belong to this team.
            static object Access(string document, string team, string preferred = "Spanish", string interpreter = "confirmed", string reference = "Page 1") => new
            {
                documentId = document,
                teamDocumentId = team,
                plan = new
                {
                    preferredLanguage = preferred, evaluationLanguage = "English", languageReference = "Page 1", specialistStatus = "not_required",
                    specialistReference = "Page 1", interpreterStatus = interpreter, interpreterReference = reference, feasibilityStatus = "confirmed", feasibilityReference = "Page 2"
                },
                finding = checkedText
            };
            var access = await File("evaluation_access_plan", "access plan");
            await host.ConflictAsync("finding_access_incomplete", reviewer, root + "/access", Access(access, plan, interpreter: "not_required"));
            await host.ConflictAsync("finding_access_incomplete", reviewer, root + "/access", Access(access, plan, reference: ""));
            await host.ConflictAsync("finding_team_missing", reviewer, root + "/access", Access(access, access));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, root + "/access", Access(access, plan));
            Check((await Version(lead, "access")).GetProperty("record") is var languages && languages.GetProperty("teamCurrent").GetBoolean() &&
                languages.GetProperty("plan").GetProperty("preferredLanguage").GetString() == "Spanish", $"Unexpected access: {languages}");

            // The family's choice is visible only with consent access.
            var family = await File("mde_family_assessment", "family assessment");
            await Bad(root + "/family-choice", new { documentId = family, choice = "silent", finding = checkedText }, "Another choice was accepted");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, root + "/family-choice", new { documentId = family, choice = "declined", finding = checkedText });
            Check((await Version(lead, "familyChoice")).GetProperty("record").GetProperty("choice").GetString() == "declined", "The choice is not shown.");
            foreach (var actor in new[] { second, member })
                Check((await Ok(actor, root)).GetProperty("familyChoice") is var hidden && hidden.GetProperty("restricted").GetBoolean() &&
                    hidden.GetProperty("versions").GetArrayLength() == 0, "The family's choice is visible without consent access.");

            // The findings belong to one version of the report.
            string[] domains = ["physical", "cognitive", "communication", "social-emotional", "adaptive"],
                sources = ["family_report", "direct_observation", "measurement", "qualified_interpretation"];
            object Domains(string document, string disposition = "verified", int take = 5) => new
            { documentId = document, items = domains.Take(take).Select(name => new { name, disposition, finding = "Synthetic finding on " + name }) };
            object Sources(string document, string? unit = "points", string disposition = "verified") => new
            {
                documentId = document,
                items = sources.Select(name => new { name, disposition, finding = "Synthetic finding from " + name, instrument = name == "measurement" ? "Synthetic scale" : null, unit = name == "measurement" ? unit : null })
            };
            object Conclusion(string document, string outcome = "eligible", string disposition = "verified") =>
                new { documentId = document, teamDocumentId = plan, outcome, disposition, finding = "Synthetic conclusion of the team" };
            var report = await File("mde_report", "report");
            Check(await Waiting(reviewer) == 1, "The report does not wait for its findings.");
            await Forbidden(second, root + "/domains", Domains(report));
            await Bad(root + "/domains", Domains(report, "normal"), "Another disposition was accepted");
            await Bad(root + "/domains", Domains(report, take: 0), "An empty list was accepted");
            await Ok(reviewer, root + "/domains", Domains(report, take: 2));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, root + "/domains", Domains(report));
            await host.ConflictAsync("finding_recorded", reviewer, root + "/domains", Domains(report, "insufficient"));
            await Bad(root + "/sources", Sources(report, null), "A measurement without a unit was accepted");
            Check(await Count(admin, $"SELECT count(*) FROM evaluation_source_evidence WHERE case_id='{caseId}'") == 0, "A refused list was saved in part.");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, root + "/sources", Sources(report));
            Check(await Waiting(reviewer) == 1, "A report without a conclusion does not wait.");

            // EI-04: an eligible conclusion opens nothing.
            async Task<string> Opened() => (string)(await Scalar(admin, $"""
                SELECT concat_ws(' ',(SELECT count(*) FROM service WHERE case_id='{caseId}'),(SELECT count(*) FROM "authorization"),
                    (SELECT count(*) FROM authorization_entry WHERE case_id='{caseId}'),(SELECT count(*) FROM plan_entry WHERE case_id='{caseId}'),
                    (SELECT count(*) FROM task WHERE case_id='{caseId}'),(SELECT count(*) FROM consent WHERE case_id='{caseId}'))
                """))!;
            var opened = await Opened();
            foreach (var (outcome, disposition) in new[] { ("probably", "verified"), ("not_decided", "verified"), ("eligible", "not_concluded") })
                await Bad(root + "/conclusion", Conclusion(report, outcome, disposition), $"{outcome} and {disposition} were accepted");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, root + "/conclusion", Conclusion(report));
            await host.ConflictAsync("finding_recorded", reviewer, root + "/conclusion", Conclusion(report, "not_eligible"));
            var concluded = (await Version(lead, "report")).GetProperty("record").GetProperty("conclusion");
            Check(concluded.GetProperty("outcome").GetString() == "eligible" && await Opened() == opened && opened.StartsWith("0 ", StringComparison.Ordinal) &&
                await Waiting(reviewer) == 0, $"The conclusion opened something: {concluded}, {opened}, {await Opened()}");
            var page = await Ok(lead, evaluationPage);
            Check(page.GetProperty("evaluationTeamConclusion").GetProperty("outcome").GetString() == "eligible" &&
                page.GetProperty("team").GetProperty("ready").GetBoolean() && page.GetProperty("access").GetProperty("ready").GetBoolean() &&
                page.GetProperty("evaluationDomainReviewReady").GetBoolean() && page.GetProperty("evaluationSourceEvidenceReady").GetBoolean() &&
                !page.GetProperty("submissionAuthorized").GetBoolean(), "The evaluation page does not show the findings.");

            // A corrected report starts without findings. A member of the team cannot judge it with another account.
            var corrected = await File("mde_report", "corrected report", report, twin);
            Check((await Version(reviewer, "report")).GetProperty("record") is var empty && empty.GetProperty("domains").GetArrayLength() == 0 &&
                empty.GetProperty("conclusion").ValueKind == JsonValueKind.Null &&
                (await Version(reviewer, "report", 1)).GetProperty("record").GetProperty("domains").GetArrayLength() == 5, "The new version inherits findings.");
            Check(!(await Version(twin, "report")).GetProperty("canRecord").GetBoolean(), "A team member is offered the findings.");
            await Forbidden(twin, root + "/domains", Domains(corrected));
            await Forbidden(twin, root + "/conclusion", Conclusion(corrected));
            await host.ConflictAsync("finding_recorded", reviewer, root + "/domains", Domains(report, "insufficient"));
            var final = await File("mde_report", "final report", corrected);

            // The offline commands record the same things under the same rules.
            var secret = LocalCredentialCrypto.NewToken();
            await Execute(admin, $"""
                CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
                GRANT eisc_packet_operator TO {login};
                INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','{reviewer}');
                """);
            await using (var connection = new NpgsqlConnection(Connection(login, secret)))
            {
                await connection.OpenAsync();
                string Hash(string text) => LocalBlobStore.Describe("originals", Pdf(text)).Sha256;
                string Domain(string document, string text) =>
                    $"SELECT eisc_record_evaluation_domain_evidence('{caseId}','{document}','{Hash(text)}','physical','verified','Synthetic finding on physical')";
                Check(await Scalar(connection, Domain(final, "final report")) as string == final &&
                    await Scalar(connection, $"SELECT eisc_record_family_assessment_choice('{caseId}','{family}','{Hash("family assessment")}','declined','{checkedText}')") as string == family &&
                    await Scalar(connection, $"SELECT eisc_record_evaluation_team_conclusion('{caseId}','{final}','{plan}','{Hash("final report")}','verified','Synthetic conclusion of the team')") as string == final,
                    "An offline command failed.");
                await Reject<PostgresException>(() => Scalar(connection, Domain(final, "report")));
                await Reject<PostgresException>(() => Scalar(connection, $"SELECT eisc_finding_read('{reviewer}','{caseId}')"));
                await Execute(admin, $"UPDATE mde_packet_principal SET actor_id='{twin}' WHERE login_name='{login}'");
                await Reject<PostgresException>(() => Scalar(connection, Domain(corrected, "corrected report")));
            }
            await Execute(admin, $"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'; ALTER ROLE {login} NOLOGIN;");
            var offline = (await Version(reviewer, "report")).GetProperty("record");
            Check(offline.GetProperty("domains").GetArrayLength() == 1 && offline.GetProperty("conclusion").GetProperty("outcome").ValueKind == JsonValueKind.Null,
                $"An offline finding is not shown: {offline}");
            await Ok(reviewer, root + "/domains", Domains(final));

            // A replaced plan needs a new team, and a member who loses the case makes the team outdated.
            await Execute(admin, $"UPDATE assignment SET \"end\"=now() WHERE id='{member}-evaluation'");
            Check(!(await Version(reviewer, "team")).GetProperty("record").GetProperty("current").GetBoolean() &&
                !(await Version(reviewer, "access")).GetProperty("record").GetProperty("teamCurrent").GetBoolean(), "A lost member is not noticed.");
            await Execute(admin, $"UPDATE assignment SET \"end\"=NULL WHERE id='{member}-evaluation'");
            var newPlan = await File("evaluation_team_plan", "new team plan", plan);
            Check((await Version(reviewer, "team")).GetProperty("record").ValueKind == JsonValueKind.Null &&
                !(await Version(reviewer, "access")).GetProperty("record").GetProperty("teamCurrent").GetBoolean(), "A new plan inherits the team.");
            var newest = await File("mde_report", "newest report", final);
            await host.ConflictAsync("finding_document_changed", reviewer, root + "/conclusion", Conclusion(newest));
            await Ok(reviewer, root + "/team", Team(newPlan));

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M22-FINDINGS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, table) in new[] { ("evaluation_team", "evaluation_team_record"), ("evaluation_access", "evaluation_access_record"),
                ("evaluation_family_choice", "evaluation_family_choice"), ("evaluation_domain", "evaluation_domain_evidence"),
                ("evaluation_source", "evaluation_source_evidence"), ("evaluation_conclusion", "evaluation_team_conclusion") })
                Check(SectionIds(records, section).Length > 0 && SectionIds(records, section).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {section}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            Check(!(await Version(reviewer, "report")).GetProperty("canRecord").GetBoolean(), "A closed case offers findings.");
            await host.ConflictAsync("document_case_closed", reviewer, root + "/domains", Domains(newest));

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['evaluation_team_record','evaluation_access_record','evaluation_family_choice',
                        'evaluation_domain_evidence','evaluation_source_evidence','evaluation_team_conclusion']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'INSERT,UPDATE,DELETE,TRUNCATE'))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_(finding|record_evaluation|record_family_assessment)_'
                        AND p.prorettype<>'trigger'::regtype AND (has_function_privilege('public',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>(p.prosecdef AND p.proname LIKE 'eisc\_finding\_%')
                          OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')<>(p.prosecdef AND p.proname LIKE 'eisc\_record\_%')))
                """), "Unexpected findings privileges or audit history.");
            await Console.Out.WriteLineAsync("M22_FINDINGS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
