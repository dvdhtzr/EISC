using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Rules;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M26 part 3. The biller of a case opens one claim for an evaluation, however many visits it took, at the rate of
    // the evaluation and with the modifier where the child's ZIP code and the delivery allow it. A second claim for
    // the same evaluation is refused. What is missing holds the claim and names who must act. A claim opened by
    // mistake is withdrawn and kept. A supplemental evaluation is claimed on its own. Every value is invented.
    private static async Task VerifyM26EvaluationClaimsAsync(NpgsqlConnection admin, string password)
    {
        const string biller = "M26-EC-BILLER", outsider = "M26-EC-OUT", coordinator = "M26-EC-COORD", evaluator = "M26-EC-EVAL",
            supervisor = "M26-EC-SUP", caseId = "M26-EC-CASE", child = "M26-EC-CHILD", report = "26260000000000000000000000000001",
            request = "26260000000000000000000000000002";
        const string page = $"/api/workspace/cases/{caseId}/claims", evaluations = page + "/evaluations";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m26-claims-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");
        // Ten in the morning at the agency, a number of days ago.
        string Visit(string id, int day, string place = "home") =>
            $"('AGY-A','{id}','{caseId}',('{Day(day)} 10:00'::timestamp AT TIME ZONE 'America/New_York'),90,'{place}','{evaluator}','{coordinator}',now())";
        string Outcome(string id, string outcome = "completed") =>
            $"('AGY-A','{id}','{caseId}','{outcome}',{(outcome == "cancelled" ? "'family'" : "NULL")},'Recorded from the visit log','{coordinator}',now())";
        string[] visits = [NewId(), NewId(), NewId()];

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(biller, "biller"), (outsider, "biller"), (coordinator, "coordinator"), (evaluator, "evaluator"), (supervisor, "supervisor")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Rory Claimed','2024-05-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M26-EC-100',
                        'referral_date','{{Day(-120)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{biller}}','biller','billing'),('{{coordinator}}','coordinator','events'),
                        ('{{supervisor}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO evaluation_visit(agency_id,id,case_id,starts_at,minutes,place,evaluator_id,planned_by,created_at)
                    VALUES {{Visit(visits[0], -10)}},{{Visit(visits[1], -9, "community")}},{{Visit(visits[2], -8)}};
                    INSERT INTO evaluation_visit_outcome(agency_id,visit_id,case_id,outcome,cancelled_by,note,recorded_by,created_at)
                    VALUES {{Outcome(visits[0])}},{{Outcome(visits[1])}},{{Outcome(visits[2])}};
                    INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES ('AGY-A','M26-EC-REPORT','originals','{{NewId()}}{{NewId()}}',10,'application/pdf','TEST',now());
                    INSERT INTO mde_packet_intake(agency_id,id,case_id,kind,blob_id,previous_id,submitted_by,created_at)
                    VALUES ('AGY-A','{{report}}','{{caseId}}','mde_report','M26-EC-REPORT',NULL,'{{evaluator}}',now());
                    INSERT INTO evaluation_submission_event(agency_id,document_id,event,case_id,occurred_on,reference,note,recorded_by,created_at)
                    VALUES ('AGY-A','{{report}}','submitted','{{caseId}}','{{Day(-7)}}','EIO-SYN-EC-1',NULL,'{{coordinator}}',now());
                    INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','{{caseId}}','address','child','new','{{Day(-100)}}',
                            jsonb_build_object('street','1 Synthetic Way','city','Bronx','state','NY','postalCode','10451'),'Synthetic test','{{coordinator}}',now()),
                        ('AGY-A','26260000000000000000000000000003','{{caseId}}','insurance','26260000000000000000000000000003','new','{{Day(-100)}}',
                            jsonb_build_object('coverage','medicaid'),'Synthetic test','{{coordinator}}',now());
                    INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,rule_json,created_by,created_at)
                    VALUES ('AGY-A','M26-EC-EVALUATION',1,'SYNTHETIC','evaluation_rate','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-30)}}','{{Day(-1)}}',
                            '{"currency":"USD","coreAmount":517.52,"supplementalAmount":310.50}','TEST',now()),
                        ('AGY-A','M26-EC-MODIFIER',1,'SYNTHETIC','rate_modifier','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-30)}}','{{Day(-1)}}',
                            '{"percent":4,"zipCodes":["10451","10452"],"activities":["core_evaluation","supplemental_evaluation","speech"],"modes":["home","community"]}',
                            'TEST',now());
                    INSERT INTO billing_authority(agency_id,id,kind,name,provider_number,route,account_id,starts_on,ends_on,reference,basis,entered_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','entity','Synthetic Agency','SYN-EC-1',NULL,NULL,'{{Day(-30)}}','{{Day(-1)}}','Synthetic entity','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','agreement',NULL,NULL,NULL,NULL,'{{Day(-30)}}','{{Day(-1)}}','Synthetic agreement','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','enrollment',NULL,NULL,'medicaid',NULL,'{{Day(-30)}}','{{Day(-1)}}','Synthetic enrollment','invented','TEST',now());
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M26-EC-PLAN','{{caseId}}',1,now()-interval '60 days','{{Day(-60)}}','{{Day(300)}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO plan_change_request(agency_id,id,case_id,plan_id,plan_version,service_id,kind,discipline,asked_by,asked_on,reason,
                        current_delivery,requested,weekly_visits,family_priority,wanted_from,entered_by,created_at)
                    VALUES ('AGY-A','{{request}}','{{caseId}}','M26-EC-PLAN',1,NULL,'supplemental_evaluation','occupational_therapy','Pediatrician',
                        '{{Day(-40)}}','Concern about fine motor skills','Speech visits at home','An OT evaluation',NULL,'Feeding and grasping',
                        '{{Day(-40)}}','{{coordinator}}',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(object body) =>
                Check((await host.SendAsync(biller, evaluations, body)).Status == HttpStatusCode.BadRequest,
                    "An invalid claim was accepted: " + JsonSerializer.Serialize(body));
            object Claim(string id, string evaluation = "core", string? requestId = null, string? evaluatorId = null) =>
                new { id, evaluation, requestId, evaluatorId };
            async Task<JsonElement> Open(string id) =>
                (await Ok(biller, page)).GetProperty("claims").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            static string[] Holds(JsonElement claim) =>
                [.. claim.GetProperty("facts").GetProperty("holds").EnumerateArray().Select(h => h.GetProperty("code").GetString()!)];

            // Only the biller of the case reads and opens its claims.
            foreach (var actor in new[] { outsider, coordinator, supervisor })
            {
                await Forbidden(actor, page);
                await Forbidden(actor, evaluations, Claim(NewId()));
            }
            var shown = await Ok(biller, page);
            var core = shown.GetProperty("evaluations").EnumerateArray().Single(x => x.GetProperty("evaluation").GetString() == "core");
            Check(core.GetProperty("visits").GetProperty("completed").GetInt32() == 3 && core.GetProperty("completed").GetBoolean() &&
                core.GetProperty("claimId").ValueKind == JsonValueKind.Null, $"The evaluation is shown wrongly: {core}");

            foreach (var body in new[]
            {
                Claim("short"), Claim(NewId(), "therapy"), Claim(NewId(), "core", request), Claim(NewId(), "core", null, evaluator),
                Claim(NewId(), "supplemental", request), Claim(NewId(), "supplemental", NewId(), evaluator),
                Claim(NewId(), "supplemental", request, coordinator)
            })
                await Invalid(body);

            // Three completed visits give one claim at the evaluation rate. A second claim is refused.
            var first = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, evaluations, Claim(first));
            await host.ConflictAsync("evaluation_claimed", biller, evaluations, Claim(NewId()));
            await host.ConflictAsync("evaluation_claim_reused", biller, evaluations, Claim(first, "supplemental", request, evaluator));
            var claim = await Open(first);
            var facts = claim.GetProperty("facts");
            var expected = ClaimRateRules.WithModifier(517.52m, 4m);
            Check(facts.GetProperty("baseAmount").GetDecimal() == 517.52m && facts.GetProperty("amount").GetDecimal() == expected &&
                expected == 538.22m && facts.GetProperty("modifier").GetProperty("applies").GetBoolean() &&
                facts.GetProperty("serviceOn").GetString() == Day(-8) && facts.GetProperty("zip").GetString() == "10451" &&
                facts.GetProperty("rate").GetProperty("id").GetString() == "M26-EC-EVALUATION",
                $"The claim is not one evaluation at its rate with the modifier: {facts}");
            Check(Holds(claim).SequenceEqual(["evaluation_report_not_accepted", "rendering_enrollment_required"]) &&
                facts.GetProperty("holds")[0].GetProperty("who").GetString() == "coordinator" &&
                facts.GetProperty("holds")[1].GetProperty("who").GetString() == "admin", $"The holds are wrong: {facts}");
            Check((await Ok(biller, page)).GetProperty("evaluations").EnumerateArray()
                .Single(x => x.GetProperty("evaluation").GetString() == "core").GetProperty("claimId").GetString() == first,
                "The evaluation does not show its claim.");

            // A visit without an outcome holds the claim. A facility is in person, a telehealth visit is not.
            var open = NewId();
            await Execute(admin, $"""
                INSERT INTO evaluation_visit(agency_id,id,case_id,starts_at,minutes,place,evaluator_id,planned_by,created_at) VALUES {Visit(open, -8, "telehealth")};
                INSERT INTO evaluation_submission_event(agency_id,document_id,event,case_id,occurred_on,reference,note,recorded_by,created_at)
                VALUES ('AGY-A','{report}','accepted','{caseId}','{Day(-6)}','EIO-SYN-EC-2',NULL,'{coordinator}',now());
                INSERT INTO billing_authority(agency_id,id,kind,account_id,starts_on,ends_on,reference,basis,entered_by,created_at)
                VALUES ('AGY-A','{NewId()}','rendering','{evaluator}','{Day(-30)}','{Day(-1)}','Synthetic rendering','invented','TEST',now());
                """);
            claim = await Open(first);
            Check(Holds(claim).SequenceEqual(["evaluation_visit_open"]), $"An open visit does not hold the claim: {claim}");
            await Execute(admin, $"INSERT INTO evaluation_visit_outcome(agency_id,visit_id,case_id,outcome,cancelled_by,note,recorded_by,created_at) VALUES {Outcome(open, "cancelled")}");
            claim = await Open(first);
            Check(Holds(claim).Length == 0 && claim.GetProperty("facts").GetProperty("amount").GetDecimal() == 538.22m,
                $"The claim is still held: {claim}");
            // A completed telehealth visit removes the modifier from the whole evaluation.
            var remote = NewId();
            await Execute(admin, $"""
                INSERT INTO evaluation_visit(agency_id,id,case_id,starts_at,minutes,place,evaluator_id,planned_by,created_at) VALUES {Visit(remote, -9, "telehealth")};
                INSERT INTO evaluation_visit_outcome(agency_id,visit_id,case_id,outcome,cancelled_by,note,recorded_by,created_at) VALUES {Outcome(remote)};
                """);
            facts = (await Open(first)).GetProperty("facts");
            Check(facts.GetProperty("amount").GetDecimal() == 517.52m && !facts.GetProperty("modifier").GetProperty("applies").GetBoolean(),
                $"The modifier applied to telehealth: {facts}");

            // A claim opened by mistake is withdrawn and kept. The evaluation can then be claimed again.
            string Withdrawal(string id) => $"{evaluations}/{id}/withdrawal";
            await Forbidden(biller, Withdrawal(NewId()), new { reason = "Opened on the wrong case" });
            await Forbidden(outsider, Withdrawal(first), new { reason = "Opened on the wrong case" });
            Check((await host.SendAsync(biller, Withdrawal(first), new { reason = "short" })).Status == HttpStatusCode.BadRequest,
                "A short reason was accepted.");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, Withdrawal(first), new { reason = "Opened before the report was final" });
            await host.ConflictAsync("evaluation_claim_withdrawn", biller, Withdrawal(first), new { reason = "Another reason for it" });
            Check((await Open(first)).GetProperty("withdrawal").GetProperty("reason").GetString() == "Opened before the report was final",
                "The withdrawal is not shown.");
            var second = NewId();
            await Ok(biller, evaluations, Claim(second));
            await host.ConflictAsync("evaluation_claimed", biller, evaluations, Claim(NewId()));

            // A supplemental evaluation is claimed on its own, once it is completed, at its own rate. It records no place,
            // so the modifier does not apply. Its authorization must be approved.
            await host.ConflictAsync("evaluation_not_completed", biller, evaluations, Claim(NewId(), "supplemental", request, evaluator));
            await Execute(admin, $"""
                INSERT INTO supplemental_evaluation_event(agency_id,id,case_id,request_id,kind,occurred_on,detail,entered_by,created_at)
                VALUES ('AGY-A','{NewId()}','{caseId}','{request}','completed','{Day(-5)}','Report received','{coordinator}',now());
                """);
            var supplemental = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, evaluations, Claim(supplemental, "supplemental", request, evaluator));
            await host.ConflictAsync("evaluation_claimed", biller, evaluations, Claim(NewId(), "supplemental", request, evaluator));
            claim = await Open(supplemental);
            facts = claim.GetProperty("facts");
            Check(facts.GetProperty("amount").GetDecimal() == 310.50m && !facts.GetProperty("modifier").GetProperty("applies").GetBoolean() &&
                Holds(claim).SequenceEqual(["supplemental_authorization_required"]), $"The supplemental claim is wrong: {facts}");

            // The reviewer export holds every claim and withdrawal.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, supervisor, caseId, "M26-CLAIMS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, supervisor, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "evaluation_claim").Length == 3 && SectionIds(exported, "evaluation_claim_void").Single() == first,
                "The export does not hold every claim.");

            // A closed case can be read and not claimed. The web login reaches the checked functions only.
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await Ok(biller, page);
            await host.ConflictAsync("claim_case_closed", biller, Withdrawal(second), new { reason = "Opened on the wrong case" });
            foreach (var change in new[] { "UPDATE evaluation_claim SET opened_by=opened_by", "DELETE FROM evaluation_claim_void",
                "TRUNCATE evaluation_claim" })
                await Reject<PostgresException>(() => Execute(admin, change));
            await Execute(admin, "SELECT set_config('eisc.m26_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m26_saved_agency'),false)");
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','evaluation_claim','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','evaluation_claim_void','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_claims_'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND NOT has_function_privilege('eisc_runtime','eisc_evaluation_claim_facts(text,text,text,text,text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('evaluation_claim_opened','evaluation_claim_withdrawn'))
                    = (SELECT count(*) FROM evaluation_claim)+(SELECT count(*) FROM evaluation_claim_void)
                """), "The audit history does not match the claims.");
            Console.WriteLine("M26_EVALUATION_CLAIMS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
