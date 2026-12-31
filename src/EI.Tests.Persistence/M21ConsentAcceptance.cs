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
    // A person without verified authority cannot sign, and a withdrawn consent stops counting at once.
    // A first authorization that arrives after the plan makes its service ready for staffing.
    private static async Task VerifyM21ConsentAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M21-CONS-COORD", other = "M21-CONS-OTHER", reviewer = "M21-CONS-REVIEW", second = "M21-CONS-SECOND",
            twin = "M21-CONS-TWIN", administrator = "M21-CONS-ADMIN", caseId = "M21-CONS-CASE", child = "M21-CONS-CHILD",
            parent = "M21-CONS-PARENT", aunt = "M21-CONS-AUNT", speech = "M21-CONS-SPEECH", therapy = "M21-CONS-THERAPY";
        var root = $"/api/workspace/cases/{caseId}";
        string consents = root + "/consents", entries = consents + "/entries", refusals = consents + "/refusals", documents = root + "/documents",
            plan = root + "/plan", authorizations = plan + "/authorizations", access = $"/api/admin/cases/{caseId}/assignments";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m21-consent-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        static string Authority(string service, string purpose, int version, string decision) => $"""
            INSERT INTO decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,relationship,decision,effective_from,reviewer_id,blob_id,finding,request_id,request_hash)
            VALUES('AGY-A','{caseId}','{parent}','{service}','{purpose}',{version},'parent','{decision}','2026-09-01T04:00:00Z','{reviewer}','M21-CONS-BLOB','Synthetic authority','{NewId()}',repeat('0',64));
            """;

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"),
                    (twin, "supervisor"), (administrator, "admin")],
                () => Execute(admin, $$"""
                    -- The coordinator holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Consent','2024-03-04','TEST',now()),
                        ('AGY-A','{{parent}}','parent',true,'Jamie Consent',NULL,'TEST',now()),('AGY-A','{{aunt}}','parent',true,'Robin Consent',NULL,'TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M21-CONS-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','staffing'),('{{coordinator}}','coordinator','plans'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{second}}','supervisor','documents_review'),
                        ('{{twin}}','supervisor','documents_review'),('{{twin}}','supervisor','consents'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES ('AGY-A','M21-CONS-BLOB','originals','{{NewId()}}{{NewId()}}',10,'application/pdf','TEST',now());
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
                    VALUES ('AGY-A','M21-CONS-PLAN','{{caseId}}',1,'2026-10-12T04:00:00Z','2026-10-12','M21-CONS-BLOB','TEST',now());
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    SELECT 'AGY-A',id,'{{caseId}}','M21-CONS-PLAN',1,discipline,'2x weekly',30,'home','home','accepted_no_first_visit','TEST',now()
                    FROM (VALUES ('{{speech}}','speech'),('{{therapy}}','occupational_therapy')) v(id,discipline);
                    """ + Authority(speech, "service_start", 1, "authorized") + Authority(speech, "telehealth", 1, "authorized")), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
            }
            async Task<string> File(string kind, string label)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(label)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(coordinator, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId = (string?)null, receivedOn = "2026-10-13" }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                return id;
            }
            async Task Verify(string id, string kind)
            {
                await Open(reviewer, id);
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind, requestId = (string?)null, finding = "Compared with the original" });
            }
            var signed = "";
            object Consent(string id, string document, string purpose = "service_start", string signer = parent, string service = speech, string on = "2026-10-12",
                string[]? recipients = null, string[]? fields = null, string channel = "written") => new
                {
                    id, documentId = document, serviceId = service, purpose, signerId = signer, signedOn = on,
                    recipients = recipients ?? ["Synthetic Speech Agency"], fields = fields ?? ["service_needs", "contact_details"], channel
                };
            string Review(string id) => $"{entries}/{id}/reviews";
            static object Decision(string id, string decision, string finding = "Signature, person and scope match the form") => new { id, decision, finding };
            static object Told(string id, string on = "2026-10-20", string source = "Parent, by phone") => new { id, toldOn = on, source };
            static object Refusal(string id, string purpose, string on = "2026-10-20", string service = speech) =>
                new { id, serviceId = service, purpose, toldOn = on, source = "Parent, by phone" };
            async Task<JsonElement[]> Known(string list = "consents") => [.. (await Ok(coordinator, consents)).GetProperty(list).EnumerateArray()];
            Task<long> Records() => Count(admin, $"SELECT count(*) FROM consent WHERE case_id='{caseId}'");
            async Task Approve(string entry)
            {
                await Open(second, signed);
                await Ok(second, Review(entry), Decision(NewId(), "approved"));
            }

            // Consent has its own assignment, for the coordinator and for the supervisor who reviews it.
            Check((await host.SendAsync("", consents)).Status == HttpStatusCode.Unauthorized, "Consents are public.");
            await Forbidden(other, consents);
            signed = await File("consent_form", "Signed consent");
            foreach (var actor in new[] { coordinator, second })
                Check(!(await Ok(actor, consents)).GetProperty("hasAccess").GetBoolean(), "The page does not say that access is missing.");
            await Forbidden(coordinator, entries, Consent(NewId(), signed));
            // Another coordinator, or the coordinator's own supervisor account, cannot be given it.
            foreach (var actor in new[] { other, twin })
                Check((await host.SendAsync(administrator, access, new { id = NewId(), scope = "consents", accountId = actor })).Status == HttpStatusCode.Conflict,
                    "Consent was granted to " + actor);
            foreach (var actor in new[] { coordinator, second }) await Ok(administrator, access, new { id = NewId(), scope = "consents", accountId = actor });
            var granted = (await Ok(administrator, access)).GetProperty("assignments").EnumerateArray()
                .Where(x => x.GetProperty("scope").GetString() == "consents").Select(x => x.GetProperty("accountId").GetString()).ToHashSet();
            Check(granted.SetEquals([coordinator, second, twin]), "The assignment list misses a consent assignment.");
            var empty = await Ok(coordinator, consents);
            Check(empty.GetProperty("canEnter").GetBoolean() && !(await Ok(second, consents)).GetProperty("canEnter").GetBoolean() &&
                empty.GetProperty("services").EnumerateArray().Single(x => x.GetProperty("id").GetString() == speech).GetProperty("signers").GetArrayLength() == 2 &&
                empty.GetProperty("services").EnumerateArray().Single(x => x.GetProperty("id").GetString() == therapy).GetProperty("signers").GetArrayLength() == 0,
                "The form is offered to the wrong person or for the wrong signer.");

            await host.ConflictAsync("consent_document_unverified", coordinator, entries, Consent(NewId(), signed));
            await Verify(signed, "consent_form");
            foreach (var actor in new[] { other, second, twin }) await Forbidden(actor, entries, Consent(NewId(), signed));
            foreach (var bad in new[]
                {
                    Consent("bad", signed), Consent(NewId(), signed, purpose: " "), Consent(NewId(), signed, on: "2099-01-01"), Consent(NewId(), signed, on: "2026-08-31"),
                    Consent(NewId(), signed, recipients: []), Consent(NewId(), signed, recipients: ["A", "A"]), Consent(NewId(), signed, recipients: [""]),
                    Consent(NewId(), signed, fields: []), Consent(NewId(), signed, channel: "fax"), Consent(NewId(), signed, service: "SVC-SPCH-001")
                })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, entries, bad, "An invalid consent was accepted: " + JsonSerializer.Serialize(bad));

            // Only a person whom a supervisor verified for this service and purpose can sign.
            await host.ConflictAsync("consent_signer_unverified", coordinator, entries, Consent(NewId(), signed, signer: aunt));
            await host.ConflictAsync("consent_signer_unverified", coordinator, entries, Consent(NewId(), signed, purpose: "provider_search"));
            await host.ConflictAsync("consent_signer_unverified", coordinator, entries, Consent(NewId(), signed, service: therapy));

            // An entry has no effect until another person approves it against the original.
            var first = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, entries, Consent(first, signed));
            await host.ConflictAsync("consent_save_reused", coordinator, entries, Consent(first, signed, channel: "phone"));
            await host.ConflictAsync("consent_pending", coordinator, entries, Consent(NewId(), signed));
            Check(await Records() == 0 && (await Ok(second, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray().Single(x =>
                x.GetProperty("caseId").GetString() == caseId).GetProperty("consents").GetInt32() == 1, "The entry took effect, or the supervisor is not told.");
            foreach (var actor in new[] { other, coordinator, twin, reviewer }) await Forbidden(actor, Review(first), Decision(NewId(), "approved"));
            await host.ConflictAsync("document_not_opened", second, Review(first), Decision(NewId(), "approved"));
            await Open(second, signed);
            await Ok(second, Review(first), Decision(NewId(), "rejected", "The form names another agency"));
            Check(await Records() == 0, "A rejected consent counts.");

            // Authority that ended before the approval is not enough.
            var started = NewId();
            await Ok(coordinator, entries, Consent(started, signed));
            await Execute(admin, Authority(speech, "service_start", 2, "hold"));
            await host.ConflictAsync("consent_signer_unverified", second, Review(started), Decision(NewId(), "approved"));
            await Execute(admin, Authority(speech, "service_start", 3, "authorized"));
            var approval = NewId();
            var approvals = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => host.SendAsync(second, Review(started), Decision(approval, "approved"))));
            Check(approvals.All(x => x.Status == HttpStatusCode.OK) && await Records() == 1, "The consent was not recorded once.");
            await host.ConflictAsync("consent_save_reused", second, Review(started), Decision(approval, "rejected"));
            await host.ConflictAsync("consent_decided", second, Review(started), Decision(NewId(), "rejected"));
            var given = (await Known()).Single();
            var consentId = given.GetProperty("id").GetString();
            string Status(string expected, int version) => $"""
                SELECT set_config('eisc.agency_id','AGY-A',true) IS NOT NULL
                    AND eisc_consent_authority_status('{caseId}','{consentId}',{version},'{coordinator}','coordinator')='{expected}'
                """;
            Check(given.GetProperty("status").GetString() == "current" && given.GetProperty("signedOn").GetString() == "2026-10-12" &&
                given.GetProperty("signer").GetString() == "Jamie Consent" && await True(admin, Status("authority_current", 1)), "The consent does not count.");

            // A refusal needs no form. It cannot hide a consent that still counts.
            await host.ConflictAsync("consent_current", coordinator, refusals, Refusal(NewId(), "service_start"));
            foreach (var bad in new[] { Refusal("bad", "telehealth"), Refusal(NewId(), "telehealth", "2099-01-01"), Refusal(NewId(), "telehealth", "2026-08-31"), Refusal(NewId(), "") })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, refusals, bad, "An invalid refusal was accepted");
            var video = NewId();
            await Ok(coordinator, entries, Consent(video, signed, "telehealth"));
            await Forbidden(second, refusals, Refusal(NewId(), "telehealth"));
            var refusal = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, refusals, Refusal(refusal, "telehealth"));
            await host.ConflictAsync("consent_save_reused", coordinator, refusals, Refusal(refusal, "telehealth", "2026-10-21"));
            await host.ConflictAsync("consent_refused", second, Review(video), Decision(NewId(), "approved"));
            await Ok(second, Review(video), Decision(NewId(), "rejected", "The family refused video visits later"));
            await host.ConflictAsync("consent_refused", coordinator, entries, Consent(NewId(), signed, "telehealth"));
            // A later signature is a new answer.
            var renewed = NewId();
            await Ok(coordinator, entries, Consent(renewed, signed, "telehealth", on: "2026-10-21"));
            await Approve(renewed);
            Check((await Known()).Count(x => x.GetProperty("status").GetString() == "current") == 2, "A new consent after a refusal does not count.");

            // A withdrawal counts at once, is recorded once, and the old form does not bring the consent back.
            var withdrawals = $"{consents}/{consentId}/withdrawals";
            foreach (var actor in new[] { other, second }) await Forbidden(actor, withdrawals, Told(NewId()));
            foreach (var bad in new[] { Told(NewId(), "2026-10-11"), Told(NewId(), "2099-01-01"), Told(NewId(), source: " ") })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, withdrawals, bad, "An invalid withdrawal was accepted");
            await Forbidden(coordinator, $"{consents}/CONSENT-SPCH/withdrawals", Told(NewId()));
            var withdrawal = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, withdrawals, Told(withdrawal));
            await host.ConflictAsync("consent_withdrawn", coordinator, withdrawals, Told(NewId()));
            given = (await Known()).Single(x => x.GetProperty("id").GetString() == consentId);
            Check(given.GetProperty("status").GetString() == "withdrawn" && given.GetProperty("withdrawnOn").GetString() == "2026-10-20" &&
                await True(admin, Status("withdrawn", 2)) && await True(admin, Status("superseded", 1)) && await Records() == 3, "The withdrawn consent still counts.");
            await host.ConflictAsync("consent_refused", coordinator, entries, Consent(NewId(), signed));
            Check((await Known("entries")).Count(x => x.GetProperty("answer").GetString() is "refused" or "withdrawn") == 2, "The page misses an answer of the family.");

            // The first authorization arrives after the plan.
            async Task<bool> Authorized() => (await Ok(coordinator, root + "/staffing")).GetProperty("decision").GetProperty("services").EnumerateArray()
                .Single(x => x.GetProperty("serviceId").GetString() == speech).GetProperty("planning").GetProperty("authorizationId").GetString() == "M21-LATE";
            static object Late(string id, string document, string number = "M21-LATE", string from = "2026-10-12", string to = "2027-10-11", int units = 40, string service = speech) =>
                new { id, serviceId = service, documentId = document, number, startsOn = from, endsOn = to, units };
            string LateReview(string id) => $"{authorizations}/{id}/reviews";
            var letter = await File("authorization", "Authorization letter");
            await host.ConflictAsync("authorization_document_unverified", coordinator, authorizations, Late(NewId(), letter));
            await Verify(letter, "authorization");
            await host.ConflictAsync("authorization_document_unverified", coordinator, authorizations, Late(NewId(), signed));
            foreach (var actor in new[] { other, reviewer, twin }) await Forbidden(actor, authorizations, Late(NewId(), letter));
            foreach (var bad in new[] { Late("bad", letter), Late(NewId(), letter, "?"), Late(NewId(), letter, to: "2026-10-11"), Late(NewId(), letter, units: 0), Late(NewId(), letter, service: "SVC-SPCH-001") })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, authorizations, bad, "An invalid authorization was accepted");
            await host.ConflictAsync("plan_authorization_used", coordinator, authorizations, Late(NewId(), letter, "AUTH-SPCH-001"));
            var late = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, authorizations, Late(late, letter));
            await host.ConflictAsync("plan_save_reused", coordinator, authorizations, Late(late, letter, units: 41));
            await host.ConflictAsync("authorization_pending", coordinator, authorizations, Late(NewId(), letter));
            Check(!await Authorized(), "An authorization counts before its approval.");
            foreach (var actor in new[] { other, coordinator, twin }) await Forbidden(actor, LateReview(late), Decision(NewId(), "approved"));
            await host.ConflictAsync("document_not_opened", second, LateReview(late), Decision(NewId(), "approved"));
            await Open(second, letter);
            var lateApproval = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(second, LateReview(late), Decision(lateApproval, "approved"));
            await host.ConflictAsync("plan_decided", second, LateReview(late), Decision(NewId(), "rejected"));
            await host.ConflictAsync("authorization_exists", coordinator, authorizations, Late(NewId(), letter, "M21-LATE-2"));
            Check(await Authorized() && (await Ok(coordinator, plan)).GetProperty("waiting").EnumerateArray().Single().GetProperty("id").GetString() == therapy &&
                await Count(admin, $"SELECT count(*) FROM task WHERE case_id='{caseId}'") == 0, "The late authorization is missing or did more than it should.");

            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M21-CONSENT", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "consent_entry").Order().SequenceEqual(new[] { first, started, video, refusal, renewed, withdrawal }.Order()) &&
                SectionIds(exported, "consent_entry_review").Contains(approval) && SectionIds(exported, "authorization_entry").Contains(late) &&
                SectionIds(exported, "authorization_entry_review").Contains(lateApproval), "The export misses an answer or an authorization.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, refusals, Refusal(NewId(), "provider_search"));
            await host.ConflictAsync("document_case_closed", coordinator, authorizations, Late(NewId(), letter, "M21-LATE-3", service: therapy));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain() AND bool_and(c.relrowsecurity AND c.relforcerowsecurity
                    AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE'))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE (p.proname LIKE 'eisc\_consent\_entry%' OR p.proname LIKE 'eisc\_authorization\_entry%')
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                FROM pg_class c WHERE c.oid IN ('consent_entry'::regclass,'consent_entry_review'::regclass,'authorization_entry'::regclass,'authorization_entry_review'::regclass)
                """), "Unexpected privileges or audit history.");
            foreach (var table in new[] { "consent_entry", "consent_entry_review", "authorization_entry", "authorization_entry_review" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));

            Console.WriteLine("M21_CONSENT_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, true);
        }
    }
}
