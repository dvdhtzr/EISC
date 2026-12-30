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
    // A supervisor verifies staffing evidence over HTTPS, and records who may
    // decide for the child. The offline commands follow the same rules.
    private static async Task VerifyM19DecisionMakersAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M19-DM-COORD", reviewer = "M19-DM-REVIEW-A", second = "M19-DM-REVIEW-B", twin = "M19-DM-TWIN",
            author = "M19-DM-AUTHOR", caseId = "M19-DM-CASE", offlineCase = "M19-DM-OFFLINE", service = "M19-DM-SPEECH",
            timing = "M19-DM-TIMING", start = "M19-DM-RESUMED", caregiver = "M19-DM-CAREGIVER", other = "M19-DM-OTHER",
            purpose = "cpse_transition";
        var login = "eisc_m19_decision_" + Guid.NewGuid().ToString("N")[..12];
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m19-decision-" + Guid.NewGuid().ToString("N"));
        var repository = new ScopedEventRepository(Connection("eisc_m2_probe", password), Agency);
        var identity = new RepositoryIdentity(Agency, coordinator, "coordination");

        static byte[] Pdf(string text) => [.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(text)];
        var plan = await new WindowsFileBlobStore(blobs).PutAsync("originals", Pdf("decision-maker plan"), "application/pdf", CancellationToken.None);
        static string NewId() => Guid.NewGuid().ToString("N");
        string Consent(string id, string signer) => $$"""
            SET TimeZone='UTC';
            INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
            VALUES ('AGY-A','{{id}}-BLOB','originals','{{NewId()}}{{NewId()}}',10,'application/pdf','TEST',now());
            INSERT INTO case_document_evidence(agency_id,id,case_id,kind,record_id,version,blob_id,reviewer_id,payload,created_by,created_at)
            VALUES ('AGY-A','{{id}}','{{caseId}}','consent','{{id}}',1,'{{id}}-BLOB','{{reviewer}}',jsonb_build_object('id','{{id}}',
                'case_id','{{caseId}}','version',1,'service_id','{{service}}','purpose','{{purpose}}','recipients',ARRAY['coordinator'],
                'fields',ARRAY['service-status'],'channel','written','signer_id','{{signer}}','signed_at','2026-10-12T12:00:00Z'::timestamptz,
                'revoked_at',NULL::timestamptz,'evidence_blob_id','{{id}}-BLOB'),'{{reviewer}}',now());
            """;

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"), (twin, "supervisor"), (author, "coordinator")],
                () => Execute(admin, $$"""
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    -- An earlier coordinator who is now also the second supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{second}}') WHERE id='{{author}}';
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
                    VALUES ('AGY-A','{{caregiver}}','parent',true,'Jordan Synthetic','TEST',now()),('AGY-A','{{other}}','parent',true,'Riley Synthetic','TEST',now()),
                        ('AGY-A','M19-DM-SAME-A','parent',true,'Sam Synthetic','TEST',now()),('AGY-A','M19-DM-SAME-B','parent',true,'Sam Synthetic','TEST',now()),
                        ('AGY-A','M19-DM-UNVERIFIED','parent',false,'Alex Synthetic','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',n.id,
                        'assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{caseId}}'),('{{offlineCase}}')) n(id) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope||'-'||case_id,case_id,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','consents'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{second}}','supervisor','documents_review'),
                        ('{{second}}','supervisor','consents'),('{{twin}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','audit_export')) a(account,role,scope)
                        CROSS JOIN (VALUES ('{{caseId}}'),('{{offlineCase}}')) n(case_id);
                    INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES ('AGY-A','M19-DM-PLAN-BLOB','originals','{{plan.Sha256}}',{{plan.LengthBytes}},'application/pdf','TEST',now());
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
                    SELECT 'AGY-A',id||'-PLAN',id,1,'2026-10-12T12:00:00Z','2026-10-12','M19-DM-PLAN-BLOB','TEST',now()
                    FROM (VALUES ('{{caseId}}'),('{{offlineCase}}')) n(id);
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    SELECT 'AGY-A',id,case_id,case_id||'-PLAN',1,'speech','weekly',30,'home','home','waiting','TEST',now()
                    FROM (VALUES ('{{service}}','{{caseId}}'),('{{service}}-OFF','{{offlineCase}}')) v(id,case_id);
                    INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
                    SELECT 'AGY-A',id,case_id,kind,author,'internal','[]',now()-interval '2 days',now()-interval '1 day',author,now()-interval '1 day'
                    FROM (VALUES ('{{timing}}','{{caseId}}','staffing_timing_reported','{{coordinator}}'),
                        ('{{timing}}-OFF','{{offlineCase}}','staffing_timing_reported','{{coordinator}}'),
                        ('{{start}}','{{caseId}}','staffing_delivery_reported_resume','{{author}}')) v(id,case_id,kind,author);
                    INSERT INTO staffing_timing_report(agency_id,id,case_id,service_id,version,evidence_event_id,request_hash,result_json,created_at)
                    SELECT 'AGY-A',encode(sha256(convert_to(event,'UTF8')),'hex'),case_id,service,1,event,repeat('0',64),
                        '{"Anchors":{"ParentSignatureOn":"2026-10-12","WrittenConsentOn":"2026-10-12","DeviceApplicability":"ordinary","SourceReference":"Synthetic plan"} }',now()-interval '1 day'
                    FROM (VALUES ('{{timing}}','{{caseId}}','{{service}}'),('{{timing}}-OFF','{{offlineCase}}','{{service}}-OFF')) v(event,case_id,service);
                    INSERT INTO staffing_delivery_report(agency_id,id,case_id,service_id,version,operation,evidence_event_id,request_hash,result_json,created_at)
                    VALUES ('AGY-A',encode(sha256('{{start}}'),'hex'),'{{caseId}}','{{service}}',1,'reported_resume','{{start}}',repeat('0',64),
                        '{"Operation":"reported_resume","OccurredAt":"2026-11-02T15:00:00Z","SourceReference":"Synthetic call"}',now()-interval '1 day');
                    """ + Consent("M19-DM-CONSENT-A", caregiver) + Consent("M19-DM-CONSENT-B", other)), blobs);

            var evidence = $"/api/workspace/cases/{caseId}/evidence";
            var documents = $"/api/workspace/cases/{caseId}/documents";
            async Task<JsonElement> List(string actor = reviewer) =>
                await host.ExpectAsync(HttpStatusCode.OK, actor, evidence, null, "The evidence list is unreadable");
            async Task<string> State(string document) => (await List()).GetProperty("documents").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == document).GetProperty("state").GetString()!;
            async Task Open(string actor, string document)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{document}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The original did not open.");
            }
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
            async Task Identify(string document, string decision = "verified") =>
                await host.ExpectAsync(HttpStatusCode.OK, reviewer, $"{documents}/{document}/reviews", new
                {
                    id = NewId(), state = await State(document), decision, kind = decision == "verified" ? "other" : null,
                    finding = "Compared with the synthetic original"
                }, "Not identified");
            async Task<string> Ready(string text)
            {
                var id = await FileAs(coordinator, text);
                await Open(reviewer, id);
                await Identify(id);
                return id;
            }

            // Staffing evidence. The dates on a plan may reveal consent, so they need their own assignment.
            async Task<HashSet<string>> Staffing(string actor = reviewer) => [.. (await List(actor)).GetProperty("items").EnumerateArray()
                .Where(x => x.GetProperty("area").GetString() == "staffing")
                .Select(x => $"{x.GetProperty("subject")}|{x.GetProperty("detail")}|{x.GetProperty("about")}|{x.GetProperty("status")}")];
            string Source(string subject, string kind) => $"{evidence}/staffing/{subject}?detail={kind}";
            Check(!(await List()).GetProperty("reviewsTiming").GetBoolean() && (await Staffing()).SetEquals([$"{start}|delivery|speech|waiting"]),
                "Timing evidence is listed without its assignment.");
            await host.ConflictAsync("evidence_consent_scope", reviewer, Source(timing, "parent_signature"), null);
            await Execute(admin, $"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                SELECT 'AGY-A','{reviewer}-consents-'||id,id,'{reviewer}','supervisor','consents',now(),'{reviewer}','TEST',now()
                FROM (VALUES ('{caseId}'),('{offlineCase}')) n(id)
                """);
            Check((await List()).GetProperty("reviewsTiming").GetBoolean() && (await Staffing()).SetEquals([$"{start}|delivery|speech|waiting",
                $"{timing}|parent_signature|speech|waiting", $"{timing}|written_consent|speech|waiting", $"{timing}|device_applicability|speech|waiting"]),
                "Unexpected staffing evidence: " + string.Join(", ", await Staffing()));
            foreach (var stranger in new[] { coordinator, twin })
                await host.ExpectAsync(HttpStatusCode.Forbidden, stranger, Source(start, "delivery"), null, stranger + " read staffing evidence");
            await host.ConflictAsync("evidence_unavailable", reviewer, Source(timing, "projected_initiation"), null);
            // The report came from another account of the second supervisor.
            Check(!(await Staffing(second)).Any(x => x.StartsWith(start)), "A supervisor is offered their own report.");

            async Task<Dictionary<string, object?>> Decision(string subject, string kind, string document, string decision = "verified")
            {
                var target = await host.ExpectAsync(HttpStatusCode.OK, reviewer, Source(subject, kind), null, "No staffing target");
                return new()
                {
                    ["id"] = NewId(), ["detail"] = kind, ["targetHash"] = target.GetProperty("targetHash").GetString(),
                    ["reviewVersion"] = target.GetProperty("reviewVersion").GetInt32(), ["documentId"] = document,
                    ["documentState"] = await State(document), ["decision"] = decision, ["finding"] = "Compared with the synthetic original"
                };
            }
            string Reviews(string subject) => $"{evidence}/staffing/{subject}/reviews";
            var page = await Ready("signed plan page");
            var unread = await FileAs(coordinator, "unread log");
            await host.ConflictAsync("document_not_opened", reviewer, Reviews(start), await Decision(start, "delivery", unread));
            await Open(reviewer, unread);
            await host.ConflictAsync("evidence_document_unverified", reviewer, Reviews(start), await Decision(start, "delivery", unread));
            await Open(second, page);
            await host.ExpectAsync(HttpStatusCode.Forbidden, second, Reviews(start), await Decision(start, "delivery", page), "A supervisor verified their own report");
            var stale = await Decision(timing, "parent_signature", page);
            var saved = await Decision(timing, "parent_signature", page);
            await host.ExpectAsync(HttpStatusCode.OK, reviewer, Reviews(timing), saved, "The staffing decision was refused");
            await host.ExpectAsync(HttpStatusCode.OK, reviewer, Reviews(timing), saved, "The repeated decision was refused");
            await host.ConflictAsync("evidence_changed", reviewer, Reviews(timing), stale);
            await host.ExpectAsync(HttpStatusCode.OK, reviewer, Reviews(start), await Decision(start, "delivery", page, "rejected"), "The rejection was refused");
            Check((await Staffing()).IsSupersetOf([$"{start}|delivery|speech|rejected", $"{timing}|parent_signature|speech|verified", $"{timing}|written_consent|speech|waiting"]) &&
                await Count(admin, $"SELECT count(*) FROM staffing_report_review WHERE case_id='{caseId}'") == 2, "The staffing decisions are not saved once.");

            // Who may decide for the child. A document must name the person first.
            string Authority(string person, string at = service) => $"{evidence}/decision-makers/{person}?service={at}&purpose={purpose}";
            async Task<JsonElement> Makers() => (await List()).GetProperty("decisionMakers");
            Check((await Makers()).GetProperty("people").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToHashSet().SetEquals([caregiver, other]),
                "The signers of consent documents are not offered.");
            await Execute(admin, $"SET session_replication_role=replica; DELETE FROM case_document_evidence WHERE id='M19-DM-CONSENT-A'; SET session_replication_role=origin;");
            Check(!(await Makers()).GetProperty("required").GetBoolean(), "A prepared case without a decision asks for authority.");
            Check((await Makers()).GetProperty("people").GetArrayLength() == 1, "A person without a document is shown.");
            await host.ConflictAsync("evidence_unavailable", reviewer, Authority(caregiver), null);

            var letter = await Ready("court letter that names Jordan Synthetic");
            async Task<object> Name(string document, string name, string? personId = null) =>
                new { documentId = document, documentState = await State(document), name, personId };
            var people = evidence + "/people";
            await host.ConflictAsync("evidence_document_unverified", reviewer, people, await Name(unread, "Jordan Synthetic"));
            foreach (var unknown in new[] { "Nobody Synthetic", "Alex Synthetic", "Maya Example" })
                await host.ConflictAsync("person_not_found", reviewer, people, await Name(letter, unknown));
            await host.ConflictAsync("person_ambiguous", reviewer, people, await Name(letter, "Sam Synthetic"));
            await host.ConflictAsync("person_not_found", reviewer, people, await Name(letter, "Sam Synthetic", caregiver));
            await host.ExpectAsync(HttpStatusCode.Forbidden, twin, people, await Name(letter, "Jordan Synthetic"), "The coordinator named a person");
            foreach (var _ in new[] { 1, 2 })
                await host.ExpectAsync(HttpStatusCode.OK, reviewer, people, await Name(letter, "  jordan   SYNTHETIC "), "The person was not named");
            Check(await Count(admin, $"SELECT count(*) FROM document_person WHERE case_id='{caseId}'") == 1, "The person was not named once.");

            async Task<Dictionary<string, object?>> Decide(string person, string decision, string document, string from = "2026-09-01", string? until = null,
                string relationship = "guardian")
            {
                var target = await host.ExpectAsync(HttpStatusCode.OK, reviewer, Authority(person), null, "No decision-maker target");
                return new()
                {
                    ["id"] = NewId(), ["serviceId"] = service, ["purpose"] = purpose, ["targetHash"] = target.GetProperty("targetHash").GetString(),
                    ["reviewVersion"] = target.GetProperty("reviewVersion").GetInt32(), ["documentId"] = document, ["documentState"] = await State(document),
                    ["relationship"] = relationship, ["decision"] = decision, ["validFrom"] = from, ["validUntil"] = until,
                    ["finding"] = "Compared with the synthetic original"
                };
            }
            string Decisions(string person) => $"{evidence}/decision-makers/{person}/reviews";
            async Task Save(string person, object body) =>
                await host.ExpectAsync(HttpStatusCode.OK, reviewer, Decisions(person), body, "The decision about " + person + " was refused");
            async Task<string?> Status(string person) => (await Makers()).GetProperty("decisions").EnumerateArray()
                .Single(x => x.GetProperty("personId").GetString() == person).GetProperty("status").GetString();
            Task<DocumentWriteResult> Bind(string consent) =>
                repository.BindDocumentAsync(identity, "consent", new DocumentWriteCommand(caseId, consent, consent + "-KEY", "0"));
            await Execute(admin, Consent("M19-DM-CONSENT-C", caregiver));

            await host.ConflictAsync("authority_document_person", reviewer, Decisions(caregiver), await Decide(caregiver, "authorized", page));
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, Decisions(caregiver), await Decide(caregiver, "authorized", letter, relationship: "unknown"), "An unknown relationship was authorized");
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, Decisions(caregiver), await Decide(caregiver, "authorized", letter, until: "2026-08-01"), "A period ends before it starts");
            foreach (var stranger in new[] { coordinator, twin })
                await host.ExpectAsync(HttpStatusCode.Forbidden, stranger, Decisions(caregiver), await Decide(caregiver, "authorized", letter), stranger + " decided");

            // Hold, a period that is over, and authority. Only the last one lets this person sign.
            await Save(caregiver, await Decide(caregiver, "hold", letter));
            Check(await Status(caregiver) == "hold" && (await Makers()).GetProperty("required").GetBoolean(), "The hold is not shown.");
            await Reject<InvalidOperationException>(() => Bind("M19-DM-CONSENT-C"));
            await Save(caregiver, await Decide(caregiver, "authorized", letter, until: "2026-11-01"));
            Check(await Status(caregiver) == "ended", "The end is not shown.");
            await Reject<InvalidOperationException>(() => Bind("M19-DM-CONSENT-C"));
            var old = await Decide(caregiver, "revoked", letter);
            var approval = await Decide(caregiver, "authorized", letter);
            await Save(caregiver, approval);
            await Save(caregiver, approval);
            await host.ConflictAsync("document_save_reused", reviewer, Decisions(caregiver), new Dictionary<string, object?>(approval) { ["decision"] = "hold" });
            await host.ConflictAsync("evidence_changed", reviewer, Decisions(caregiver), old);
            Check(await Status(caregiver) == "authorized" &&
                await Count(admin, $"SELECT count(*) FROM decision_authority_review WHERE case_id='{caseId}'") == 3, "The decisions are not saved once.");
            // EI acceptance: a caregiver without verified authority cannot be the consent signer.
            await Reject<InvalidOperationException>(() => Bind("M19-DM-CONSENT-B"));
            string ConsentIs(string status) => $"""
                SELECT set_config('eisc.agency_id','AGY-A',true) IS NOT NULL
                    AND eisc_consent_authority_status('{caseId}','M19-DM-CONSENT-C',1,'{coordinator}','coordinator')='{status}'
                """;
            Check((await Bind("M19-DM-CONSENT-C")).Version == 1 && await True(admin, ConsentIs("authority_current")), "The authorized caregiver cannot sign.");
            await Save(caregiver, await Decide(caregiver, "revoked", letter));
            Check(await Status(caregiver) == "revoked" && await True(admin, ConsentIs("review_required")), "A revoked authority still supports the consent.");
            await Open(reviewer, letter);
            await Identify(letter, "rejected");
            await host.ConflictAsync("evidence_document_unverified", reviewer, Decisions(caregiver), await Decide(caregiver, "authorized", letter));

            // The offline commands see the same facts and give the same result.
            var secret = LocalCredentialCrypto.NewToken();
            await Execute(admin, $"""
                CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
                GRANT eisc_packet_operator TO {login};
                INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','{reviewer}');
                """);
            await using (var operatorLogin = new NpgsqlConnection(Connection(login, secret)))
            {
                await operatorLogin.OpenAsync();
                var address = LocalBlobStore.Describe("originals", Pdf("signed plan page"));
                async Task<string?> Text(string query, params (string, object)[] values) => (string?)await Scalar(operatorLogin, query, values);
                Check(await Text($"SELECT eisc_staffing_review_source('{caseId}','{service}','{timing}','written_consent')->>'targetHash'") ==
                    (await host.ExpectAsync(HttpStatusCode.OK, reviewer, Source(timing, "written_consent"), null, "No target")).GetProperty("targetHash").GetString(),
                    "The offline staffing command sees other facts.");
                Check(await Text($"SELECT eisc_decision_review_source('{caseId}','{caregiver}','{service}','{purpose}')->>'targetHash'") ==
                    (await host.ExpectAsync(HttpStatusCode.OK, reviewer, Authority(caregiver), null, "No target")).GetProperty("targetHash").GetString(),
                    "The offline authority command sees other facts.");
                Check(await Text($"""
                    SELECT eisc_staffing_review_decide('{offlineCase}','{service}-OFF','{timing}-OFF','parent_signature',@id,0,
                        eisc_staffing_review_source('{offlineCase}','{service}-OFF','{timing}-OFF','parent_signature')->>'targetHash',
                        @hash,@length,'application/pdf','verified','Compared with the synthetic original')
                    """, ("id", NewId()), ("hash", address.Sha256), ("length", address.LengthBytes)) is not null, "The offline staffing command failed.");
                Check(await Text($"""
                    SELECT eisc_decision_review_decide('{caseId}','{caregiver}','{service}','{purpose}',@id,4,
                        eisc_decision_review_source('{caseId}','{caregiver}','{service}','{purpose}')->>'targetHash',
                        @hash,@length,'application/pdf','guardian','authorized','2026-09-01T04:00:00Z',NULL,'Compared with the synthetic original')
                    """, ("id", NewId()), ("hash", address.Sha256), ("length", address.LengthBytes)) is not null, "The offline authority command failed.");
                await Reject<PostgresException>(() => Text($"SELECT eisc_staffing_review_source('DEMO-001','{service}','{timing}','written_consent')::text"));
                await Reject<PostgresException>(() => Text($"SELECT eisc_evidence_person('{reviewer}','{caseId}','{letter}','','Jordan Synthetic',NULL)::text"));
            }
            await Execute(admin, $"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'; ALTER ROLE {login} NOLOGIN;");
            Check(await True(admin, $"""
                SELECT (SELECT count(*)=2 AND count(DISTINCT (kind,version,blob_id,source_hash,reviewer_id,decision,finding))=1 FROM staffing_report_review
                        WHERE kind='parent_signature' AND case_id IN ('{caseId}','{offlineCase}'))
                    AND (SELECT count(*)=2 AND count(DISTINCT (relationship,effective_from,effective_to,reviewer_id,finding))=1 FROM decision_authority_review
                        WHERE case_id='{caseId}' AND version IN (3,5))
                """), "The browser and the offline command registered different evidence.");

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M19-DECISION", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(records, "document_person").Length == 1 && SectionIds(records, "browser_evidence_review").Length == 6 &&
                SectionIds(records, "decision_authority_review").Length == 5, "The export does not hold every decision.");

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','document_person','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator','document_person','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_runtime','decision_authority_review','SELECT,INSERT')
                    AND NOT has_table_privilege('eisc_runtime','staffing_report_review','INSERT')
                    AND (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='document_person'::regclass)
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_(evidence|staffing_review|decision_review)_'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')
                            <>(p.proname IN ('eisc_evidence_list','eisc_evidence_source','eisc_evidence_decide',
                                'eisc_evidence_person','eisc_evidence_authority_source','eisc_evidence_authority_decide'))))
                    AND EXISTS (SELECT 1 FROM audit_event WHERE action='document_person_named')
                """), "Unexpected decision-maker privileges or audit history.");
            foreach (var change in new[] { "UPDATE document_person SET created_at=created_at", "DELETE FROM document_person", "TRUNCATE document_person" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M19_DECISION_MAKERS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
