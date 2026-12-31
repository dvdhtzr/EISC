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
    // T10, second half: the official plan and authorization for an approved reduction are entered by the coordinator
    // and compared by a supervisor with the request and the signed consent. Until the change takes effect, the
    // authorization stays as it is. Then plan version 2 and the new authorization exist, earlier billing stays with
    // version 1, and claims on or after a backdated effective date are flagged to be checked again.
    private static async Task VerifyM23OfficialChangeAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M23-OFF-COORD", reviewer = "M23-OFF-REVIEW", second = "M23-OFF-SECOND", outsider = "M23-OFF-OUT",
            caseId = "M23-OFF-CASE", child = "M23-OFF-CHILD", speech = "M23-OFF-SPEECH", instruction = "M23-OFF-SI";
        const string root = $"/api/workspace/cases/{caseId}", changes = root + "/changes", requests = changes + "/requests", documents = root + "/documents";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m23-official-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"), (outsider, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Official','2024-03-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M23-OFF-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{second}}','supervisor','documents_review')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M23-OFF-PLAN','{{caseId}}',1,'2026-10-12T04:00:00Z','2026-10-12','2027-04-11',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M23-OFF-PLAN',1,'speech','2x weekly',30,'home','home','accepted_no_first_visit','TEST',now()),
                        ('AGY-A','{{instruction}}','{{caseId}}','M23-OFF-PLAN',1,'special_instruction','2x weekly',60,'home','home','accepted_no_first_visit','TEST',now());
                    INSERT INTO "authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                    VALUES ('AGY-A','M23-OFF-AUTH',1,'{{speech}}','2026-10-12','2027-04-11',48,'TEST',now()),
                        ('AGY-A','M23-OFF-AUTH-SI',1,'{{instruction}}','2026-10-12','2027-04-11',48,'TEST',now());
                    UPDATE service SET authorization_id='M23-OFF-AUTH',authorization_version=1 WHERE id='{{speech}}';
                    UPDATE service SET authorization_id='M23-OFF-AUTH-SI',authorization_version=1 WHERE id='{{instruction}}';
                    INSERT INTO consent(agency_id,id,case_id,service_id,purpose,recipients,fields,channel,signer_id,signed_at,version,evidence_blob_id,created_by,created_at)
                    SELECT 'AGY-A',x.id,'{{caseId}}',x.service,'service_start',ARRAY['coordinator'],ARRAY['service_needs'],'written',
                        '{{child}}','2026-10-12T12:00:00Z',1,document_blob_id,'TEST',now()
                    FROM plan CROSS JOIN (VALUES ('M23-OFF-CONSENT','{{speech}}'),('M23-OFF-CONSENT-SI','{{instruction}}')) x(id,service) WHERE plan.id='IFSP-001';
                    INSERT INTO billing_line(agency_id,id,case_id,service_id,authorization_id,authorization_version,service_date,computed_minutes,
                        counted_minutes,units,rate_version,amount,created_by,created_at)
                    VALUES ('AGY-A','M23-OFF-LINE-BEFORE','{{caseId}}','{{speech}}','M23-OFF-AUTH',1,'{{Day(-20)}}',30,30,2,'synthetic',38.18,'TEST',now()),
                        ('AGY-A','M23-OFF-LINE-AFTER','{{caseId}}','{{speech}}','M23-OFF-AUTH',1,'{{Day(-3)}}',30,30,2,'synthetic',38.18,'TEST',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid entry was accepted: " + JsonSerializer.Serialize(body));
            async Task<string> File(string kind, string label)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(label)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(coordinator, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId = (string?)null, receivedOn = Day() }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                await Open(reviewer, id);
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind, requestId = (string?)null, finding = "Compared with the original" });
                return id;
            }
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
            }
            static object Request(string id, string service, string kind = "frequency", int? visits = 1) =>
                new { id, serviceId = service, kind, discipline = (string?)null, askedBy = "Parent, Avery Official", askedOn = "2026-12-01",
                    reason = "The parent says two visits a week are too tiring", currentDelivery = "Two visits a week at home",
                    requested = "One visit a week", weeklyVisits = visits, familyPriority = "Fewer visits during the winter", wantedFrom = "2026-12-08" };
            static object Step(string step, string on, string reference) => new { step, occurredOn = on, reference, note = (string?)null, rightsFollowUp = (string?)null };
            async Task<string> Approved(string service, string kind = "frequency", int? visits = 1)
            {
                var id = NewId();
                await Ok(coordinator, requests, Request(id, service, kind, visits));
                await Ok(coordinator, $"{requests}/{id}/steps", Step("submitted", "2026-12-02", "EIOD-OFF-1"));
                await Ok(coordinator, $"{requests}/{id}/steps", Step("approved", "2026-12-05", "EIOD-OFF-DEC-1"));
                return id;
            }
            static object Official(string id, string plan, string authorization, string on, string frequency = "1x weekly", int visits = 1, int minutes = 30,
                string mode = "home", string location = "home", string ends = "2027-04-11", int units = 24) =>
                new { id, planDocumentId = plan, authorizationDocumentId = authorization, effectiveOn = on, frequency, weeklyVisits = visits, minutes, mode,
                    location, authorizationEndsOn = ends, authorizationUnits = units };
            static object Review(string id, string decision = "approved", string finding = "Plan, authorization, request and consent agree") =>
                new { id, decision, finding };
            async Task<JsonElement> Item(string actor, string id) => (await Ok(actor, changes)).GetProperty("requests").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id);
            async Task<string[]> Attention() => [.. (await Ok(coordinator, "/api/workspace/queue")).GetProperty("attention").EnumerateArray()
                .Where(x => x.GetProperty("caseId").GetString() == caseId && x.GetProperty("serviceId").GetString() == speech).Select(x => x.GetProperty("kind").GetString()!)];
            const string records = """
                SELECT jsonb_build_object('a',(SELECT jsonb_agg(to_jsonb(x) ORDER BY id,version) FROM "authorization" x WHERE service_id LIKE 'M23-OFF-%'),
                    's',(SELECT jsonb_agg(to_jsonb(x) ORDER BY id) FROM service x WHERE case_id='M23-OFF-CASE'),
                    'p',(SELECT jsonb_agg(to_jsonb(x) ORDER BY id,version) FROM plan x WHERE case_id='M23-OFF-CASE'))::text
                """;
            var before = (string?)await Scalar(admin, records);

            var reduction = await Approved(speech);
            string official = root + $"/changes/requests/{reduction}/official", review = official + "/review", effect = official + "/effect";
            var plan = await File("family_plan", "Synthetic official plan, version 2");
            var letter = await File("authorization", "Synthetic official authorization");

            // The coordinator enters the official change only for an approved request, with verified documents.
            var entry = NewId();
            foreach (var actor in new[] { reviewer, outsider }) await Forbidden(actor, official, Official(entry, plan, letter, Day(-7)));
            foreach (var body in new[]
            {
                Official("short", plan, letter, Day(-7)), Official(entry, letter, letter, Day(-7)), Official(entry, plan, plan, Day(-7)),
                Official(entry, plan, letter, "2026-11-30"), Official(entry, plan, letter, Day(-7), visits: 15), Official(entry, plan, letter, Day(-7), minutes: 0),
                Official(entry, plan, letter, Day(-7), mode: "coordination"), Official(entry, plan, letter, Day(-7), ends: Day(-8)),
                Official(entry, plan, letter, Day(-7), units: -1), Official(entry, plan, letter, Day(-7), frequency: " ")
            }) await Invalid(coordinator, official, body);
            var pending = NewId();
            await Ok(coordinator, requests, Request(pending, instruction, "setting", null));
            await host.ConflictAsync("change_not_approved", coordinator, root + $"/changes/requests/{pending}/official", Official(NewId(), plan, letter, Day(-7)));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, official, Official(entry, plan, letter, Day(-7)));
            await host.ConflictAsync("change_official_reused", coordinator, official, Official(entry, plan, letter, Day(-6)));
            await host.ConflictAsync("change_official_open", coordinator, official, Official(NewId(), plan, letter, Day(-7)));
            Check(((string?)await Scalar(admin, records)) == before, "An entered change changed the plan.");
            var item = await Item(reviewer, reduction);
            Check(item.GetProperty("official").GetProperty("status").GetString() == "pending" &&
                item.GetProperty("official").GetProperty("consent").GetString() == "counts" &&
                item.GetProperty("official").GetProperty("canReview").GetBoolean() &&
                !(await Item(coordinator, reduction)).GetProperty("official").GetProperty("canReview").GetBoolean(), $"The entry is shown wrongly: {item}");
            Check((await Ok(reviewer, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray()
                .Single(x => x.GetProperty("caseId").GetString() == caseId).GetProperty("changes").GetInt32() == 1, "The supervisor's queue misses the change.");

            // A supervisor compares the originals with the request and the consent, and decides.
            var decision = NewId();
            await Forbidden(coordinator, review, Review(decision));
            await Invalid(reviewer, review, Review(decision, "maybe"));
            await Invalid(reviewer, review, Review(decision, finding: "short"));
            await host.ConflictAsync("change_documents_not_opened", second, review, Review(decision));
            await Open(second, plan);
            await host.ConflictAsync("change_documents_not_opened", second, review, Review(decision));
            await Open(second, letter);
            for (var attempt = 0; attempt < 2; attempt++) await Ok(second, review, Review(decision));
            await host.ConflictAsync("change_review_reused", second, review, Review(decision, "rejected"));
            await host.ConflictAsync("change_reviewed", reviewer, review, Review(NewId()));
            Check(((string?)await Scalar(admin, records)) == before, "An approved official change acted before it was put in effect.");
            Check((await Attention()).Contains("plan_change_effective"), "The queue does not ask to put the change in effect.");

            // In effect: plan version 2, the new authorization and the new schedule. Earlier claims stay with version 1.
            await Forbidden(reviewer, effect, new { });
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, effect, new { });
            Check(await True(admin, $"""
                SELECT (SELECT count(*) FROM plan WHERE case_id='{caseId}')=2
                    AND (SELECT effective_from FROM plan WHERE case_id='{caseId}' AND version=2)='{Day(-7)}'
                    AND (SELECT authorization_version=2 AND plan_version=2 AND frequency='1x weekly' FROM service WHERE id='{speech}')
                    AND (SELECT authorization_version=1 AND plan_version=2 AND frequency='2x weekly' FROM service WHERE id='{instruction}')
                    AND (SELECT start_date='{Day(-7)}' AND balance_units=24 FROM "authorization" WHERE id='M23-OFF-AUTH' AND version=2)
                    AND (SELECT count(*) FROM billing_line WHERE case_id='{caseId}' AND authorization_version=1)=2
                """), "The official change was not put in effect exactly: " + await Scalar(admin, records));
            item = await Item(reviewer, reduction);
            var flags = (await Ok(reviewer, changes)).GetProperty("billingFlags").EnumerateArray().Select(x => x.GetProperty("lineId").GetString()).ToArray();
            Check(flags.SequenceEqual(["M23-OFF-LINE-AFTER"]) && item.GetProperty("status").GetString() == "in_effect" &&
                (await Ok(reviewer, changes)).GetProperty("plan").GetProperty("version").GetInt32() == 2, $"Earlier claims are not flagged: {string.Join(",", flags)}");
            Check(!(await Attention()).Any(x => x.StartsWith("plan_change_", StringComparison.Ordinal)), "The queue keeps the finished change.");

            // A change that takes effect later leaves the authorization as it is until then (T10).
            var later = pending;
            await Ok(coordinator, $"{requests}/{later}/steps", Step("submitted", "2026-12-02", "EIOD-OFF-2"));
            await Ok(coordinator, $"{requests}/{later}/steps", Step("approved", "2026-12-05", "EIOD-OFF-DEC-2"));
            string laterOfficial = root + $"/changes/requests/{later}/official";
            var laterPlan = await File("family_plan", "Synthetic official plan, version 3");
            var laterLetter = await File("authorization", "Synthetic authorization for daycare");
            await Ok(coordinator, laterOfficial, Official(NewId(), laterPlan, laterLetter, Day(5), "2x weekly", 2, 60, "community", "Synthetic daycare"));
            await Open(second, laterPlan);
            await Open(second, laterLetter);
            await Ok(second, laterOfficial + "/review", Review(NewId()));
            var middle = (string?)await Scalar(admin, records);
            await host.ConflictAsync("change_not_yet_effective", coordinator, laterOfficial + "/effect", new { });
            Check(((string?)await Scalar(admin, records)) == middle, "A later change acted early.");

            // A rejection lets the coordinator enter the change again. Without a consent that counts, it cannot be approved.
            await Execute(admin, $"""
                INSERT INTO consent SELECT (jsonb_populate_record(c,jsonb_build_object('version',2,'revoked_at',now()))).* FROM consent c WHERE id='M23-OFF-CONSENT'
                """);
            var withdrawn = await Approved(speech, "frequency", 2);
            string withdrawnOfficial = root + $"/changes/requests/{withdrawn}/official";
            var again = await File("family_plan", "Synthetic plan after withdrawal");
            var againLetter = await File("authorization", "Synthetic letter after withdrawal");
            var rejected = NewId();
            await Ok(coordinator, withdrawnOfficial, Official(rejected, again, againLetter, Day()));
            await Open(second, again);
            await Open(second, againLetter);
            Check((await Item(second, withdrawn)).GetProperty("official").GetProperty("consent").GetString() == "missing", "The withdrawn consent counts.");
            await host.ConflictAsync("change_consent_missing", second, withdrawnOfficial + "/review", Review(NewId()));
            await Ok(second, withdrawnOfficial + "/review", Review(NewId(), "rejected", "The consent for speech was withdrawn"));
            await Ok(coordinator, withdrawnOfficial, Official(NewId(), again, againLetter, Day()));

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M23-OFFICIAL", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var table in new[] { "plan_change_official", "plan_change_official_review", "plan_change_effect", "plan_change_billing_flag" })
                Check(SectionIds(exported, table).Length > 0 && SectionIds(exported, table).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {table}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, laterOfficial + "/effect", new { });

            foreach (var change in new[] { "UPDATE plan_change_official SET frequency=frequency", "DELETE FROM plan_change_effect",
                "TRUNCATE plan_change_billing_flag", "DELETE FROM plan_change_official_review" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['plan_change_official','plan_change_official_review','plan_change_effect','plan_change_billing_flag']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_plan_change_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('plan_change_official','plan_change_official_review','plan_change_effect'))
                        =(SELECT count(*) FROM plan_change_official)+(SELECT count(*) FROM plan_change_official_review)+(SELECT count(*) FROM plan_change_effect)
                """), "Unexpected change privileges or audit history.");
            await Console.Out.WriteLineAsync("M23_OFFICIAL_CHANGE_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
