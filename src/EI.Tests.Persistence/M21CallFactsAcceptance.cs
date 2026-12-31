using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using EI.Rules;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // What the coordinator checks before a call, each with who verified it and when. A fact that was only
    // reported never shows as verified, and the first-visit task closes only on verified delivery (T02).
    private static async Task VerifyM21CallFactsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M21-FACT-COORD", reviewer = "M21-FACT-REVIEW", caseId = "M21-FACT-CASE", child = "M21-FACT-CHILD",
            parent = "M21-FACT-PARENT", speech = "M21-FACT-SPEECH", therapy = "M21-FACT-THERAPY", visitTask = "M21-FACT-VISIT",
            start = "M21-FACT-START", old = "M21-FACT-OLD";
        var root = $"/api/workspace/cases/{caseId}";
        var documents = root + "/documents";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m21-facts-" + Guid.NewGuid().ToString("N"));
        var repository = new ScopedEventRepository(Connection("eisc_m2_probe", password), Agency);
        var identity = new RepositoryIdentity(Agency, coordinator, "coordination");
        static string NewId() => Guid.NewGuid().ToString("N");
        static string Event(string id, string kind, string at, string facts = "[]", string? previous = null) => $"""
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,confirmed_facts,bt_effective_at,st_known_at,prev_event_id,created_by,created_at)
            VALUES ('AGY-A','{id}','{caseId}','{kind}','{coordinator}','live_phone','{facts}','{at}',now(),{(previous is null ? "NULL" : $"'{previous}'")},'{coordinator}',now());
            """;

        try
        {
            await using var host = await BrowserHost.StartAsync(password, [(coordinator, "coordinator"), (reviewer, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Noa Facts','2024-03-04','TEST',now()),('AGY-A','{{parent}}','parent',true,'Jamie Facts',NULL,'TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M21-FACT-100',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','consents')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            async Task<JsonElement> Facts() => (await Ok(coordinator, root + "/coordinator")).GetProperty("facts");
            Task Grant(string scope) => Execute(admin, $"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','{coordinator}-{scope}','{caseId}','{coordinator}','coordinator','{scope}',now()-interval '1 day','{reviewer}','TEST',now())
                """);
            static bool Empty(JsonElement facts, string name) => facts.GetProperty(name) is var value &&
                (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0);
            void Proof(JsonElement fact, string status, string by) =>
                Check(fact.GetProperty("proof") is var proof && proof.GetProperty("status").GetString() == status && proof.GetProperty("by").GetString() == by &&
                    proof.GetProperty("at").GetDateTimeOffset() is var at && at <= DateTimeOffset.UtcNow && at > DateTimeOffset.UtcNow.AddDays(-1),
                    $"Expected {status} by {by}, not {fact}");
            async Task<JsonElement> Start(string service) => (await Facts()).GetProperty("starts").EnumerateArray()
                .Single(x => x.GetProperty("serviceId").GetString() == service);
            async Task<JsonElement[]> Consents(string purpose) => [.. (await Facts()).GetProperty("consents").EnumerateArray()
                .Where(x => x.GetProperty("purpose").GetString() == purpose)];
            async Task Open(string id)
            {
                using var response = await host.RequestAsync(reviewer, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
            }
            async Task<string> State(string id) => (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString()!;
            async Task Decide(string id, string kind, string decision = "verified")
            {
                await Open(id);
                await Ok(reviewer, $"{documents}/{id}/reviews", new
                {
                    id = NewId(), state = await State(id), decision, kind = decision == "verified" ? kind : null, requestId = (string?)null,
                    finding = "Compared with the original"
                });
            }
            async Task<string> Filed(string kind)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(id)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(coordinator, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label = "Synthetic " + kind, requestId = (string?)null, receivedOn = "2026-10-13" }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                await Decide(id, kind);
                return id;
            }

            // Every group of facts needs the same access as the records it comes from.
            await Execute(admin, Event("M21-FACT-MONTH", "monthly_monitoring_conversation", "2026-11-03T15:00:00Z"));
            var hidden = await Facts();
            Check(new[] { "plan", "starts", "concern", "consents", "promise" }.All(x => Empty(hidden, x)) &&
                hidden.GetProperty("access").EnumerateObject().Count(x => x.Value.ValueKind == JsonValueKind.False) == 3, "Facts are shown without access: " + hidden);
            foreach (var scope in new[] { "plans", "staffing", "consents" }) await Grant(scope);
            Check(Empty(await Facts(), "plan"), "A plan is shown that nobody entered.");

            // The plan is a report until a supervisor approved it against the original.
            var signed = await Filed("family_plan");
            var entry = NewId();
            object Service(string discipline) => new { discipline, accepted = true, weeklyVisits = 2, minutes = 30, mode = "home", location = (string?)null, authorization = (object?)null };
            await Ok(coordinator, root + "/plan/entries", new
            {
                id = entry, documentId = signed, signedOn = "2026-10-12", effectiveFrom = "2026-10-12", effectiveTo = (string?)null,
                outcomes = new[] { "Noa asks for a snack with a word" }, services = new[] { Service("speech"), Service("occupational_therapy") }
            });
            Proof((await Facts()).GetProperty("plan"), "reported", coordinator);
            await Ok(reviewer, $"{root}/plan/entries/{entry}/reviews", new { id = NewId(), decision = "approved", finding = "Every service matches the signed plan" });
            var plan = (await Facts()).GetProperty("plan");
            Proof(plan, "verified", reviewer);
            Check(plan.GetProperty("signedOn").GetString() == "2026-10-12" && (await Facts()).GetProperty("starts").EnumerateArray()
                .All(x => x.GetProperty("proof").ValueKind == JsonValueKind.Null && x.GetProperty("startedOn").ValueKind == JsonValueKind.Null), "A plan shows as a start.");
            // A document that is rejected later takes the proof with it.
            await Decide(signed, "family_plan", "rejected");
            Proof((await Facts()).GetProperty("plan"), "review", reviewer);
            await Decide(signed, "family_plan");
            Proof((await Facts()).GetProperty("plan"), "verified", reviewer);

            // A reported start stays a report, and its task stays open.
            var services = (await Facts()).GetProperty("starts").EnumerateArray().ToDictionary(x => x.GetProperty("discipline").GetString()!, x => x.GetProperty("serviceId").GetString()!);
            var talk = services["speech"];
            await Execute(admin, Event(start, "staffing_delivery_reported_start", "2026-10-20T15:00:00Z") + $$"""
                -- The offer behind this report does not matter here.
                SET session_replication_role=replica;
                INSERT INTO staffing_delivery_report(agency_id,id,case_id,service_id,version,offer_revision,provider_id,operation,evidence_event_id,request_hash,result_json,created_at)
                VALUES ('AGY-A','{{NewId()}}{{NewId()}}','{{caseId}}','{{talk}}',1,1,'SYN-PROVIDER','reported_start','{{start}}',repeat('0',64),
                    '{"Report":{"State":"start_reported_unverified","ReportedAt":"2026-10-20T15:00:00Z"} }',now());
                SET session_replication_role=DEFAULT;
                INSERT INTO task(agency_id,id,case_id,service_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
                VALUES ('AGY-A','{{visitTask}}','{{caseId}}','{{talk}}','confirm_first_visit','{{coordinator}}',now(),'synthetic','open','TEST',now());
                """);
            var reported = await Start(talk);
            Proof(reported, "reported", coordinator);
            Check(reported.GetProperty("startedOn").GetString() == "2026-10-20", "The reported day is missing.");
            Task Close(string proof, string key) => repository.CloseFollowupAsync(identity, new(caseId, visitTask, proof, key, "1"));
            await Reject<Exception>(() => Close(start, "M21-FACT-CLOSE-REPORT"));
            Check(await True(admin, $"SELECT status='open' FROM task WHERE id='{visitTask}'"), "A report closed the first-visit task.");

            // A supervisor verifies the visit. Only now can the coordinator close the task.
            var record = await Filed("other");
            var target = await Ok(reviewer, $"{root}/evidence/stage/verified_first_visit?detail={talk}");
            var visit = NewId();
            await Ok(reviewer, $"{root}/evidence/stage/verified_first_visit/reviews", new
            {
                id = visit, detail = talk, targetHash = target.GetProperty("targetHash").GetString(), reviewVersion = target.GetProperty("reviewVersion").GetInt32(),
                documentId = record, documentState = await State(record), decision = "verified", finding = "Compared with the visit record",
                occurredAt = "2026-10-21T15:00:00Z", endedAt = "2026-10-21T15:30:00Z"
            });
            var verified = await Start(talk);
            Proof(verified, "verified", reviewer);
            Check(verified.GetProperty("startedOn").GetString() == "2026-10-21" && (await Start(services["occupational_therapy"])).GetProperty("proof").ValueKind == JsonValueKind.Null &&
                await True(admin, $"SELECT status='open' FROM task WHERE id='{visitTask}'"), "The verified visit is shown wrongly, or closed the task.");
            await Close("stage-review-" + visit, "M21-FACT-CLOSE");
            Proof(await Start(talk), "verified", reviewer);
            // A correction of the verified record needs a new look.
            await Execute(admin, Event("M21-FACT-FIX", "first_visit", "2026-10-22T15:00:00Z", previous: "stage-review-" + visit));
            Proof(await Start(talk), "review", reviewer);

            // The last concern, what was asked for and the last promise are reports.
            MonthlyMonitoringBody Talk(string? concern, params MonitoringConcernResolution[] solved) => new("conversation", parent,
                DateTimeOffset.Parse("2026-11-03T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "Synthetic conversation", [], null, null, null, null, null, null,
                concern, solved, new DateOnly(2026, 12, 1), "Monthly call");
            async Task Month(int version, MonthlyMonitoringBody body, params MonitoringConcern[] open)
            {
                var result = new MonthlyMonitoringResult(version, new DateOnly(2026, 11, 1), coordinator, "M21-FACT-MONTH", DateTimeOffset.UtcNow, [], body, open);
                await Execute(admin, $"""
                    INSERT INTO monthly_monitoring(agency_id,id,case_id,version,report_month,contact_outcome,evidence_event_id,request_hash,result_json,created_at)
                    VALUES ('AGY-A','{NewId()}{NewId()}','{caseId}',{version},'2026-11-01','conversation','{(version == 1 ? "M21-FACT-MONTH" : "M21-FACT-MONTH-2")}',repeat('0',64),'{JsonSerializer.Serialize(result)}',now())
                    """);
            }
            var worry = new MonitoringConcern("concern-1", "Why did the therapist miss Tuesday?", 1, DateTimeOffset.Parse("2026-11-03T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
            await Month(1, Talk(worry.Question), worry);
            var facts = await Facts();
            Proof(facts.GetProperty("concern"), "reported", coordinator);
            Proof(facts.GetProperty("promise"), "reported", coordinator);
            Check(facts.GetProperty("concern").GetProperty("text").GetString() == worry.Question && facts.GetProperty("concern").GetProperty("openedOn").GetString() == "2026-11-03" &&
                facts.GetProperty("concern").GetProperty("isOpen").GetBoolean() && facts.GetProperty("promise").GetProperty("text").GetString() == "Monthly call" &&
                facts.GetProperty("promise").GetProperty("dueOn").GetString() == "2026-12-01", "The concern or the next contact is wrong: " + facts);
            await Execute(admin, Event("M21-FACT-MONTH-2", "monthly_monitoring_conversation", "2026-11-04T15:00:00Z"));
            await Month(2, Talk(null, new MonitoringConcernResolution("concern-1", "The visit was made up")));
            Check(!(await Facts()).GetProperty("concern").GetProperty("isOpen").GetBoolean(), "A solved concern shows as open.");

            const string promise = """[{"id":"commitment","text":"Send the visit times","attributedTo":"osc"}]""";
            await Execute(admin, Event(old, "service_coordination", "2026-11-10T15:00:00Z", promise) + $"""
                INSERT INTO task(agency_id,id,case_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
                VALUES ('AGY-A','M21-FACT-PROMISE','{caseId}','coordinator_followup','{coordinator}','2026-11-12T15:00:00Z','event_commitment:{old}:commitment','open','TEST',now());
                """);
            var promised = (await Facts()).GetProperty("promise");
            Proof(promised, "reported", coordinator);
            Check(promised.GetProperty("text").GetString() == "Send the visit times" && promised.GetProperty("dueOn").GetString() == "2026-11-12" &&
                promised.GetProperty("promisedOn").GetString() == "2026-11-10" && promised.GetProperty("isOpen").GetBoolean(), "The last promise is wrong: " + promised);
            await Execute(admin, Event(old + "-2", "service_coordination", "2026-11-10T15:00:00Z", promise.Replace("Send", "Mail", StringComparison.Ordinal), old));
            Proof((await Facts()).GetProperty("promise"), "review", coordinator);

            Check(Empty(await Facts(), "requests"), "A request is shown that nobody made.");
            var request = NewId();
            await Ok(coordinator, root + "/document-requests", new { id = request, kind = "other", label = "Hearing report", recipient = "Synthetic clinic", requestedOn = "2026-11-02" });
            var asked = (await Facts()).GetProperty("requests").EnumerateArray().Single();
            Proof(asked, "reported", coordinator);
            Check(asked.GetProperty("label").GetString() == "Hearing report" && asked.GetProperty("requestedOn").GetString() == "2026-11-02", "The request is wrong: " + asked);
            await Ok(coordinator, $"{root}/document-requests/{request}/steps", new { step = "withdrawn", occurredOn = "2026-11-03", reason = "Asked twice" });
            Check(Empty(await Facts(), "requests"), "A withdrawn request shows as open.");

            // A refusal limits the call at once. An approved form is verified, and a withdrawal replaces it.
            await Ok(coordinator, root + "/consents/refusals", new { id = NewId(), serviceId = talk, purpose = "telehealth", toldOn = "2026-10-20", source = "Parent, by phone" });
            var refused = (await Consents("telehealth")).Single();
            Proof(refused, "reported", coordinator);
            Check(refused.GetProperty("answer").GetString() == "refused" && refused.GetProperty("answeredOn").GetString() == "2026-10-20", "The refusal is wrong: " + refused);
            var form = await Filed("consent_form");
            await Execute(admin, $"""
                INSERT INTO decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,relationship,decision,effective_from,reviewer_id,blob_id,finding,request_id,request_hash)
                SELECT 'AGY-A','{caseId}','{parent}','{talk}','service_start',1,'parent','authorized','2026-09-01T04:00:00Z','{reviewer}',d.blob_id,'Synthetic authority','{NewId()}',repeat('0',64)
                FROM case_document_upload d WHERE d.id='{form}'
                """);
            var consent = NewId();
            await Ok(coordinator, root + "/consents/entries", new
            {
                id = consent, documentId = form, serviceId = talk, purpose = "service_start", signerId = parent, signedOn = "2026-10-12",
                recipients = new[] { "Synthetic Speech Agency" }, fields = new[] { "service_needs" }, channel = "written"
            });
            Check((await Consents("service_start")).Length == 0, "A consent counts before its approval.");
            await Ok(reviewer, $"{root}/consents/entries/{consent}/reviews", new { id = NewId(), decision = "approved", finding = "Signature, person and scope match the form" });
            var given = (await Consents("service_start")).Single();
            Proof(given, "verified", reviewer);
            Check(given.GetProperty("answer").GetString() == "given" && given.GetProperty("recipients")[0].GetString() == "Synthetic Speech Agency", "The consent is wrong: " + given);
            // An authority that ended does not verify anything.
            await Execute(admin, $"""
                INSERT INTO decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,relationship,decision,effective_from,reviewer_id,blob_id,finding,request_id,request_hash)
                SELECT agency_id,case_id,person_id,service_id,purpose,2,relationship,'revoked',effective_from,reviewer_id,blob_id,finding,'{NewId()}',request_hash
                FROM decision_authority_review WHERE case_id='{caseId}' AND version=1
                """);
            Proof((await Consents("service_start")).Single(), "review", reviewer);
            var kept = (await Ok(coordinator, root + "/consents")).GetProperty("consents").EnumerateArray().Single().GetProperty("id").GetString();
            await Ok(coordinator, $"{root}/consents/{kept}/withdrawals", new { id = NewId(), toldOn = "2026-10-20", source = "Parent, by phone" });
            var withdrawn = (await Consents("service_start")).Single();
            Proof(withdrawn, "reported", coordinator);
            Check(withdrawn.GetProperty("answer").GetString() == "withdrawn", "The withdrawal is wrong: " + withdrawn);

            // Records that nobody verified in EISC are reports, as in the seeded case.
            await Execute(admin, $"""
                INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
                VALUES ('AGY-A','{speech}-VISIT','{caseId}','first_visit','{coordinator}','in_person','[]','2026-10-15T15:00:00Z',now(),'{coordinator}',now());
                INSERT INTO service SELECT (jsonb_populate_record(s,jsonb_build_object('id','{therapy}','first_visit_on','2026-10-15','first_visit_evidence_event_id','{speech}-VISIT'))).*
                FROM service s WHERE s.id='{talk}'
                """);
            Proof(await Start(therapy), "reported", coordinator);

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain() AND bool_and(p.prosecdef AND has_function_privilege('eisc_runtime',p.oid,'EXECUTE')
                    AND NOT has_function_privilege('public',p.oid,'EXECUTE') AND NOT has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE'))
                FROM pg_proc p WHERE p.proname='eisc_call_facts'
                """), "Unexpected privileges or audit history.");
            Console.WriteLine("M21_FACTS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, true);
        }
    }
}
