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
    // A supervisor verifies stage, intake and signing evidence over HTTPS from
    // a filed document. The offline command follows the same rules.
    private static async Task VerifyM19EvidenceAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M19-EV-COORD", reviewer = "M19-EV-REVIEW-A", second = "M19-EV-REVIEW-B",
            twin = "M19-EV-TWIN", unassigned = "M19-EV-UNASSIGNED", caseId = "M19-EV-CASE", offlineCase = "M19-EV-OFFLINE",
            service = "M19-EV-SPEECH", contact = "M19-EV-CONTACT", contactTask = "M19-EV-CONTACT-TASK",
            visitTask = "M19-EV-VISIT-TASK", policy = "M19-EV-SIGNING", system = "SYNTHETIC-SIGNING";
        var login = "eisc_m19_evidence_" + Guid.NewGuid().ToString("N")[..12];
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m19-evidence-" + Guid.NewGuid().ToString("N"));
        var repository = new ScopedEventRepository(Connection("eisc_m2_probe", password), Agency);
        var identity = new RepositoryIdentity(Agency, coordinator, "coordination");

        static byte[] Pdf(string text) => [.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(text)];
        var plan = await new WindowsFileBlobStore(blobs).PutAsync("originals", Pdf("plan"), "application/pdf", CancellationToken.None);

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"), (twin, "supervisor"), (unassigned, "supervisor")],
                () => Execute(admin, $$"""
                    -- The coordinator holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',n.id,
                        'assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{caseId}}'),('{{offlineCase}}')) n(id) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope||'-'||case_id,case_id,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','intake'),('{{coordinator}}','coordinator','staffing'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{second}}','supervisor','documents_review'),
                        ('{{twin}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope)
                        CROSS JOIN (VALUES ('{{caseId}}'),('{{offlineCase}}')) n(case_id);
                    INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES ('AGY-A','M19-EV-PLAN-BLOB','originals','{{plan.Sha256}}',{{plan.LengthBytes}},'application/pdf','TEST',now());
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
                    VALUES ('AGY-A','M19-EV-PLAN','{{caseId}}',1,'2026-10-12T12:00:00Z','2026-10-12','M19-EV-PLAN-BLOB','TEST',now());
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    SELECT 'AGY-A',id,'{{caseId}}','M19-EV-PLAN',1,discipline,'weekly',30,'home','home','in_progress','TEST',now()
                    FROM (VALUES ('{{service}}','speech'),('M19-EV-COORDINATION','service_coordination')) v(id,discipline);
                    INSERT INTO event(agency_id,id,case_id,kind,author_id,participant_id,channel,confirmed_facts,papone_json,
                        bt_effective_at,st_known_at,created_by,created_at)
                    VALUES ('AGY-A','{{contact}}','{{caseId}}','service_coordination','{{coordinator}}','PRN-001','live_phone',
                        '[{"id":"F1","text":"Parent confirmed the first contact.","attributedTo":"parent"},
                          {"id":"intake_initial_contact","text":"Actual initial contact","attributedTo":"osc"}]',
                        '{"authorName":"Synthetic Coordinator","signatureStatus":"unsigned","content":{"participantId":"PRN-001",
                          "participantResponse":"Parent agreed to go on.","purpose":"First contact","outcome":"Contact made"} }',
                        now()-interval '2 days',now()-interval '1 day','{{coordinator}}',now()-interval '1 day');
                    INSERT INTO task(agency_id,id,case_id,service_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
                    VALUES ('AGY-A','{{visitTask}}','{{caseId}}','{{service}}','confirm_first_visit','{{coordinator}}',now(),'synthetic','open','TEST',now()),
                        ('AGY-A','{{contactTask}}','{{caseId}}',NULL,'initial_contact','{{coordinator}}',now(),'synthetic','open','TEST',now());
                    INSERT INTO event SELECT (jsonb_populate_record(e,'{"id":"{{contact}}-OFF","case_id":"{{offlineCase}}"}')).* FROM event e WHERE e.id='{{contact}}';
                    INSERT INTO task SELECT (jsonb_populate_record(t,'{"id":"{{contactTask}}-OFF","case_id":"{{offlineCase}}"}')).* FROM task t WHERE t.id='{{contactTask}}';
                    INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,created_by,created_at)
                    VALUES ('AGY-A','{{policy}}',1,'SYNTHETIC','papone_external_signing','SYNTHETIC-NOT-AUTHORITATIVE','fixture',
                        CURRENT_DATE-1,'{"approved":true,"system":"{{system}}"}','TEST',now()-interval '1 day');
                    """), blobs);

            var evidence = $"/api/workspace/cases/{caseId}/evidence";
            var documents = $"/api/workspace/cases/{caseId}/documents";
            static string NewId() => Guid.NewGuid().ToString("N");
            var visitAt = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1).AddHours(16), TimeSpan.Zero);

            async Task<string> FileAs(string actor, string text)
            {
                var id = NewId();
                var file = new ByteArrayContent(Pdf(text));
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await host.ExpectAsync(HttpStatusCode.OK, actor, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind = "other", label = text, receivedOn = "2026-11-02" }, ApiJson)), "details" },
                    { file, "file", "document" }
                }, "Not filed");
                return id;
            }
            async Task<JsonElement> List(string actor) =>
                await host.ExpectAsync(HttpStatusCode.OK, actor, evidence, null, "The evidence list is unreadable");
            async Task<string> State(string document) => (await List(reviewer)).GetProperty("documents").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == document).GetProperty("state").GetString()!;
            async Task Open(string actor, string document)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{document}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The original did not open.");
            }
            // Files, opens and identifies a document, as part 2 of M19 does it.
            async Task<string> Ready(string text, string kind = "other")
            {
                var id = await FileAs(coordinator, text);
                await Open(reviewer, id);
                await host.ExpectAsync(HttpStatusCode.OK, reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state = await State(id), decision = "verified", kind, finding = "Compared with the synthetic original" }, "Not identified");
                return id;
            }
            static string At(string area, string subject, string? detail) =>
                $"{area}/{Uri.EscapeDataString(subject)}" + (detail is null ? "" : "?detail=" + Uri.EscapeDataString(detail));
            async Task<JsonElement> Target(string area, string subject, string? detail = null, string actor = reviewer) =>
                await host.ExpectAsync(HttpStatusCode.OK, actor, $"{evidence}/{At(area, subject, detail)}", null, $"No {area} target");
            async Task<Dictionary<string, object?>> Decision(string area, string subject, string? detail, string document,
                string decision = "verified", object? more = null)
            {
                var target = await Target(area, subject, detail);
                var body = new Dictionary<string, object?>
                {
                    ["id"] = NewId(), ["detail"] = detail, ["targetHash"] = target.GetProperty("targetHash").GetString(),
                    ["reviewVersion"] = target.GetProperty("reviewVersion").GetInt32(), ["documentId"] = document,
                    ["documentState"] = await State(document), ["decision"] = decision, ["finding"] = "Compared with the synthetic original"
                };
                foreach (var property in more?.GetType().GetProperties() ?? []) body[property.Name] = property.GetValue(more);
                return body;
            }
            string Reviews(string area, string subject) => $"{evidence}/{At(area, subject, null)}/reviews";
            async Task Save(string area, string subject, object body, string actor = reviewer) =>
                await host.ExpectAsync(HttpStatusCode.OK, actor, Reviews(area, subject), body, $"The {area} decision was refused");
            async Task Refused(string code, string area, string subject, object body, string actor = reviewer) =>
                await host.ConflictAsync(code, actor, Reviews(area, subject), body);
            async Task<string?> Status(string area, string subject, string? detail = null) =>
                (await List(reviewer)).GetProperty("items").EnumerateArray().Single(x => x.GetProperty("area").GetString() == area &&
                    x.GetProperty("subject").GetString() == subject && x.GetProperty("detail").GetString() == detail).GetProperty("status").GetString();

            // Only an assigned supervisor who is another person than the coordinator.
            Check((await host.SendAsync("", evidence)).Status == HttpStatusCode.Unauthorized, "The evidence is public.");
            foreach (var stranger in new[] { coordinator, twin, unassigned })
            {
                await host.ExpectAsync(HttpStatusCode.Forbidden, stranger, evidence, null, stranger + " read the evidence list");
                await host.ExpectAsync(HttpStatusCode.Forbidden, stranger, $"{evidence}/stage/signed_health_evidence", null, stranger + " read a target");
            }
            var items = (await List(reviewer)).GetProperty("items").EnumerateArray()
                .Select(x => $"{x.GetProperty("area")}|{x.GetProperty("subject")}|{x.GetProperty("detail")}|{x.GetProperty("status")}").ToHashSet();
            Check(items.SetEquals(["stage|signed_health_evidence||waiting", "stage|written_opt_out||waiting", "stage|verified_cpse_notification||waiting",
                "stage|verified_ei_closure||waiting", $"stage|verified_first_visit|{service}|waiting",
                $"intake|{contactTask}|{contact}|waiting", $"signing|{contact}||waiting"]), "Unexpected evidence list: " + string.Join(", ", items));

            // The document comes first: opened, identified as the right kind, and not the reviewer's own.
            var unread = await FileAs(coordinator, "health form, not opened");
            await Refused("document_not_opened", "stage", "signed_health_evidence",
                await Decision("stage", "signed_health_evidence", null, unread, more: new { occurredAt = visitAt }));
            await Open(second, unread);
            await Refused("document_not_opened", "stage", "signed_health_evidence",
                await Decision("stage", "signed_health_evidence", null, unread, more: new { occurredAt = visitAt }));
            await Open(reviewer, unread);
            await Refused("evidence_document_unverified", "stage", "signed_health_evidence",
                await Decision("stage", "signed_health_evidence", null, unread, more: new { occurredAt = visitAt }));
            var letter = await Ready("letter");
            await Refused("evidence_document_kind", "stage", "signed_health_evidence",
                await Decision("stage", "signed_health_evidence", null, letter, more: new { occurredAt = visitAt }));
            var own = await FileAs(reviewer, "own upload");
            await Open(reviewer, own);
            await host.ExpectAsync(HttpStatusCode.Forbidden, reviewer, Reviews("stage", "verified_ei_closure"),
                await Decision("stage", "verified_ei_closure", null, own, "rejected"), "An own upload was used as evidence");
            foreach (var stranger in new[] { coordinator, twin, unassigned })
                await host.ExpectAsync(HttpStatusCode.Forbidden, stranger, Reviews("stage", "verified_ei_closure"),
                    await Decision("stage", "verified_ei_closure", null, letter, more: new { occurredAt = visitAt }), stranger + " verified evidence");

            // Verified health evidence, saved once when the answer was lost.
            var health = await Ready("signed health form", "health_form");
            var saved = await Decision("stage", "signed_health_evidence", null, health, more: new { occurredAt = visitAt });
            await Save("stage", "signed_health_evidence", saved);
            await Save("stage", "signed_health_evidence", saved);
            await Refused("document_save_reused", "stage", "signed_health_evidence",
                new Dictionary<string, object?>(saved) { ["finding"] = "Another synthetic finding" });
            Check(await Status("stage", "signed_health_evidence") == "verified" &&
                await Count(admin, $"SELECT count(*) FROM stage_evidence_review WHERE case_id='{caseId}'") == 1, "The health evidence is not saved once.");
            var another = await Ready("another health form", "health_form");
            await Refused("evidence_health_source", "stage", "signed_health_evidence",
                await Decision("stage", "signed_health_evidence", null, another, more: new { occurredAt = visitAt }));

            // First visit: actual times, a rejected original, and a page that is out of date.
            var record = await Ready("visit record");
            Task<Dictionary<string, object?>> Visit(string document, DateTimeOffset? start, DateTimeOffset? end, string decision = "verified") =>
                Decision("stage", "verified_first_visit", service, document, decision, new { occurredAt = start, endedAt = end });
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, Reviews("stage", "verified_first_visit"), await Visit(record, visitAt, null), "A visit needs no end");
            await Refused("evidence_time", "stage", "verified_first_visit", await Visit(record, visitAt, visitAt.AddMinutes(-1)));
            await Refused("evidence_time", "stage", "verified_first_visit", await Visit(record, DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(1).AddMinutes(30)));
            var stale = await Visit(record, visitAt, visitAt.AddMinutes(30));
            await Save("stage", "verified_first_visit", await Visit(letter, null, null, "rejected"));
            await Refused("evidence_original_rejected", "stage", "verified_first_visit", await Visit(letter, visitAt, visitAt.AddMinutes(30)));
            await Refused("evidence_changed", "stage", "verified_first_visit", stale);
            await Refused("document_changed", "stage", "verified_first_visit",
                new Dictionary<string, object?>(await Visit(record, visitAt, visitAt.AddMinutes(30))) { ["documentState"] = new string('0', 64) });
            var visit = await Visit(record, visitAt, visitAt.AddMinutes(30));
            await Save("stage", "verified_first_visit", visit);
            Check(await True(admin, $"SELECT status='open' FROM task WHERE id='{visitTask}'"), "Verifying closed a task.");
            Check((await repository.CloseFollowupAsync(identity, new(caseId, visitTask, "stage-review-" + visit["id"], "M19-EV-CLOSE-VISIT", "1"))).Status == "closed",
                "The coordinator could not close the first-visit task.");

            // An intake milestone, and its correction after the task was closed.
            var call = await Ready("call log");
            await Refused("evidence_unavailable", "intake", contactTask, new Dictionary<string, object?>(
                await Decision("intake", contactTask, contact, call)) { ["detail"] = "M19-EV-MISSING" });
            await Save("intake", contactTask, await Decision("intake", contactTask, contact, call));
            await Refused("evidence_registered", "intake", contactTask, await Decision("intake", contactTask, contact, call));
            Check((await repository.CloseFollowupAsync(identity, new(caseId, contactTask, contact, "M19-EV-CLOSE-CONTACT", "1"))).Status == "closed",
                "The coordinator could not close the intake task.");
            await Execute(admin, $"""
                INSERT INTO event SELECT (jsonb_populate_record(e,jsonb_build_object('id','{contact}-2','prev_event_id',e.id,
                    'papone_json',jsonb_set(e.papone_json,ARRAY['content','outcome'],'"Contact made, wording corrected"'),
                    'st_known_at',now(),'created_at',now()))).* FROM event e WHERE e.id='{contact}'
                """);
            Check(await Status("reconciliation", contactTask, contact + "-2") == "waiting", "The corrected milestone is not listed.");
            await Save("reconciliation", contactTask, await Decision("reconciliation", contactTask, contact + "-2", call));
            Check(await Status("reconciliation", contactTask, contact + "-2") == "verified", "The corrected milestone is not verified.");

            // Signing evidence must name the note, its author, the time and an approved system.
            const string note = contact + "-2";
            var receipt = await Ready("signing receipt");
            var digest = (await Target("signing", note)).GetProperty("targetHash").GetString();
            var signedAt = new DateTimeOffset((DateTime)(await Scalar(admin, "SELECT clock_timestamp()"))!);
            Task<Dictionary<string, object?>> Signing(string? noteHash, string signer = coordinator, DateTimeOffset? at = null, int version = 1) =>
                Decision("signing", note, null, receipt, more: new
                {
                    noteHash, signerId = signer, signedAt = at ?? signedAt, receipt = "SYNTHETIC-RECEIPT-1", policyId = policy, policyVersion = version
                });
            await Refused("evidence_receipt_mismatch", "signing", note, await Signing(new string('0', 64)));
            await Refused("evidence_receipt_mismatch", "signing", note, await Signing(digest, reviewer));
            await Refused("evidence_receipt_mismatch", "signing", note, await Signing(digest, at: signedAt.AddDays(-3)));
            await Refused("evidence_signing_policy", "signing", note, await Signing(digest, version: 2));
            await Save("signing", note, await Signing(digest));
            var shown = (await repository.ReadCoordinatorCaseAsync(identity, caseId)).PaponeSigningReviews.Single();
            Check(shown is { EventId: note, Status: "verified_external_evidence", ReviewerId: reviewer }, $"The coordinator does not see the signature: {shown}");

            // The offline command gives the same result for the same evidence.
            var secret = LocalCredentialCrypto.NewToken();
            await Execute(admin, $"""
                CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
                GRANT eisc_packet_operator TO {login};
                INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','{reviewer}');
                """);
            await using (var operatorLogin = new NpgsqlConnection(Connection(login, secret)))
            {
                await operatorLogin.OpenAsync();
                var address = LocalBlobStore.Describe("originals", Pdf("signed health form"));
                async Task<object?> Offline(string target, DateTimeOffset at) => await Scalar(operatorLogin, """
                    SELECT eisc_stage_evidence_decide(@case_id,'signed_health_evidence',NULL,@id,0,
                        eisc_stage_evidence_source(@case_id,'signed_health_evidence',NULL)->>'targetHash',
                        @hash,@length,'application/pdf','verified','Compared with the synthetic original',@at,NULL)
                    """, ("case_id", target), ("id", NewId()), ("hash", address.Sha256), ("length", address.LengthBytes), ("at", at));
                Check(await Offline(offlineCase, visitAt) is string, "The offline command failed.");
                await Reject<PostgresException>(() => Offline(offlineCase, visitAt.AddDays(5)));
                foreach (var (source, area, subject, detail) in new[]
                {
                    ("eisc_intake_reconciliation_source(@case_id,@subject,@detail)", "reconciliation", contactTask, note),
                    ("eisc_papone_signing_source(@case_id,@subject)", "signing", note, null)
                })
                    Check((string?)await Scalar(operatorLogin, $"SELECT {source}->>'targetHash'", ("case_id", caseId), ("subject", subject), ("detail", detail ?? ""))
                        == (await Target(area, subject, detail)).GetProperty("targetHash").GetString(), $"The offline {area} command sees other facts.");
                Check(await Scalar(operatorLogin, """
                    SELECT eisc_intake_review_decide(@case_id,@task,@event,@id,0,eisc_intake_review_source(@case_id,@task,@event)->>'targetHash',
                        @hash,@length,'application/pdf','verified','Compared with the synthetic original')
                    """, ("case_id", offlineCase), ("task", contactTask + "-OFF"), ("event", contact + "-OFF"), ("id", NewId()),
                    ("hash", address.Sha256), ("length", address.LengthBytes)) is string, "The offline intake command failed.");
                Check(await Scalar(operatorLogin, """
                    SELECT eisc_papone_signing_decide(@case_id,@event,@id,0,eisc_papone_signing_source(@case_id,@event)->>'targetHash',
                        @hash,@length,'application/pdf','rejected','Compared with the synthetic original',NULL,NULL,NULL,NULL,NULL,NULL,NULL)
                    """, ("case_id", offlineCase), ("event", contact + "-OFF"), ("id", NewId()), ("hash", address.Sha256),
                    ("length", address.LengthBytes)) is string, "The offline signing command failed.");
                await Reject<PostgresException>(() => Offline("DEMO-001", visitAt));
                await Reject<PostgresException>(() => Scalar(operatorLogin, $"SELECT eisc_evidence_list('{reviewer}','{caseId}')"));
            }
            await Execute(admin, $"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'; ALTER ROLE {login} NOLOGIN;");
            Check(await True(admin, $"""
                SELECT count(*)=2 AND count(DISTINCT (e.kind,e.blob_id,e.reviewer_id,e.service_id,v.kind,v.author_id,v.channel,v.start_ts,v.end_ts,
                    v.confirmed_facts,v.source_blob_id,v.bt_effective_at,r.version,r.decision,r.finding,r.blob_id))=1
                FROM stage_evidence_review r JOIN case_stage_evidence e ON e.id=r.stage_evidence_id JOIN event v ON v.id=e.event_id
                WHERE r.kind='signed_health_evidence' AND r.case_id IN ('{caseId}','{offlineCase}')
                """), "The browser and the offline command registered different evidence.");

            // The reviewer export says which document each browser decision used.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M19-EVIDENCE", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(records, "browser_evidence_review").Length == 6 && SectionIds(records, "browser_evidence_review").Length ==
                await Count(admin, $"SELECT count(*) FROM browser_evidence_review WHERE case_id='{caseId}'"), "The export does not hold every browser decision.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await Refused("evidence_unavailable", "stage", "verified_ei_closure", new Dictionary<string, object?>(saved) { ["id"] = NewId() });

            // The browser's database login has the checked functions and nothing else.
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','browser_evidence_review','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator','browser_evidence_review','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_runtime','case_stage_evidence','INSERT')
                    AND NOT has_table_privilege('eisc_runtime','stage_evidence_review','SELECT,INSERT')
                    AND (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='browser_evidence_review'::regclass)
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_(evidence|stage_evidence|papone_signing|intake_review|intake_operator|intake_reconciliation)_'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')
                            <>(p.proname IN ('eisc_evidence_list','eisc_evidence_source','eisc_evidence_decide',
                                'eisc_evidence_person','eisc_evidence_authority_source','eisc_evidence_authority_decide',
                                'eisc_papone_signing_projection','eisc_intake_reconciliation_projection'))))
                    AND (SELECT count(*) FROM browser_evidence_review w JOIN audit_event a ON a.target_id=w.id
                        AND a.actor_id=w.reviewed_by AND a.action ~ '_(verified|rejected)$')=(SELECT count(*) FROM browser_evidence_review)
                """), "Unexpected evidence privileges or audit history.");
            foreach (var change in new[] { "UPDATE browser_evidence_review SET created_at=created_at", "DELETE FROM browser_evidence_review", "TRUNCATE browser_evidence_review" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M19_EVIDENCE_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
