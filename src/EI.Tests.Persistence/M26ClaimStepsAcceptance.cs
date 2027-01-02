using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M26 part 5. A supervisor with the billing review of the case approves a claim that nothing holds, and fixes its
    // amount. The supervisor did not open it and did not record its visit. The biller releases it only while the
    // records give the same amount, and records its submission once, with a claim reference used once. A change
    // after the approval needs a new approval. A released claim cannot be withdrawn. Every value is invented.
    private static async Task VerifyM26ClaimStepsAsync(NpgsqlConnection admin, string password)
    {
        const string biller = "M26-CS-BILLER", coordinator = "M26-CS-COORD", reviewer = "M26-CS-REVIEW", twin = "M26-CS-TWIN",
            stranger = "M26-CS-STRANGER", manager = "M26-CS-ADMIN", caseId = "M26-CS-CASE", child = "M26-CS-CHILD",
            speech = "M26-CS-SPEECH", auth = "M26-CS-AUTH";
        const string page = $"/api/workspace/cases/{caseId}/claims", steps = page + "/steps",
            delivered = $"/api/workspace/cases/{caseId}/service-visits/delivered",
            documents = $"/api/workspace/cases/{caseId}/documents", authority = "/api/workspace/billing-authority";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m26-claim-steps-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            // The values of this test are in force 90 to 61 days ago, apart from those of the other claim tests.
            await using var host = await BrowserHost.StartAsync(password,
                [(biller, "biller"), (coordinator, "coordinator"), (reviewer, "supervisor"), (twin, "supervisor"), (stranger, "supervisor"),
                    (manager, "admin")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Rowan Stepped','2024-05-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M26-CS-100',
                        'referral_date','{{Day(-150)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{biller}}','biller','billing'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{reviewer}}','supervisor','billing_review'),('{{twin}}','supervisor','billing_review')) a(account,role,scope);
                    -- The account change is checked against the agency of the session.
                    SELECT set_config('eisc.agency_id','AGY-A',false);
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M26-CS-PLAN','{{caseId}}',1,now()-interval '120 days','{{Day(-120)}}','{{Day(300)}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,
                        created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M26-CS-PLAN',1,'speech','1x weekly',30,'home','home','accepted_no_first_visit','TEST',now());
                    INSERT INTO "authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                    VALUES ('AGY-A','{{auth}}',1,'{{speech}}','{{Day(-90)}}','{{Day(-61)}}',5,'TEST',now());
                    UPDATE service SET authorization_id='{{auth}}',authorization_version=1 WHERE id='{{speech}}';
                    INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','{{caseId}}','address','child','new','{{Day(-130)}}',
                            jsonb_build_object('street','3 Synthetic Way','city','Bronx','state','NY','postalCode','10451'),'Synthetic test','{{coordinator}}',now()),
                        ('AGY-A','26260000000000000000000000000005','{{caseId}}','insurance','26260000000000000000000000000005','new','{{Day(-130)}}',
                            jsonb_build_object('coverage','medicaid'),'Synthetic test','{{coordinator}}',now());
                    INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,rule_json,created_by,created_at)
                    VALUES ('AGY-A','M26-CS-VISITS',1,'SYNTHETIC','direct_service_rate','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-90)}}','{{Day(-61)}}',
                            '{"currency":"USD","visits":[{"discipline":"speech","mode":"home","amountPerVisit":83.78,"caregiverLogRequired":false}]}','TEST',now()),
                        ('AGY-A','M26-CS-MODIFIER',1,'SYNTHETIC','rate_modifier','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-90)}}','{{Day(-61)}}',
                            '{"percent":4,"zipCodes":["10451"],"activities":["speech"],"modes":["home","community"]}','TEST',now());
                    INSERT INTO billing_authority(agency_id,id,kind,name,provider_number,route,account_id,starts_on,ends_on,reference,basis,entered_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','entity','Synthetic Agency','SYN-CS-1',NULL,NULL,'{{Day(-90)}}','{{Day(-61)}}','Synthetic entity','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','agreement',NULL,NULL,NULL,NULL,'{{Day(-90)}}','{{Day(-61)}}','Synthetic agreement','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','enrollment',NULL,NULL,'medicaid',NULL,'{{Day(-90)}}','{{Day(-61)}}','Synthetic enrollment','invented','TEST',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid step was accepted: " + JsonSerializer.Serialize(body));
            async Task<string> File(string kind, string label)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(label)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(coordinator, documents, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId = (string?)null, receivedOn = Day(-1) }, ApiJson)), "details" },
                    { file, "file", "document" }
                });
                return id;
            }
            async Task Verify(string id, string kind)
            {
                using (var response = await host.RequestAsync(reviewer, $"{documents}/{id}/original"))
                    Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind, requestId = (string?)null, finding = "Compared with the original" });
            }
            var provider = NewId();
            await Ok(manager, authority, new
            {
                id = provider, kind = "provider", name = "Synthetic Therapist CS", providerNumber = "SLP-CS-1", discipline = "speech",
                route = (string?)null, accountId = (string?)null, endsId = (string?)null, startsOn = Day(-200), endsOn = (string?)null,
                reference = "Synthetic provider roster", basis = "invented", note = (string?)null
            });
            async Task<string> Claim(int day, int minutes, bool verified)
            {
                var note = await File("session_note", $"Synthetic session note, day {day}");
                if (verified) await Verify(note, "session_note");
                var visit = NewId();
                await Ok(coordinator, delivered, new
                {
                    id = visit, serviceId = speech, source = "session_note", visitedOn = Day(day), providerId = provider, startTime = "10:00",
                    minutes, mode = "home", sessionNoteId = note, progress = (string?)null, reportedBy = (string?)null, note = (string?)null
                });
                var claim = NewId();
                await Ok(biller, page + "/visits", new { id = claim, visitId = visit });
                return claim;
            }
            var first = await Claim(-80, 30, true);
            var second = await Claim(-79, 30, true);
            var held = await Claim(-78, 25, false);

            object Step(string id, string claim, string step, string? note = null, string? submittedOn = null, string? reference = null) =>
                new { id, kind = "visit", claimId = claim, step, note, submittedOn, reference };
            async Task<JsonElement> Progress(string actor, string claim) => (await Ok(actor, page)).GetProperty("visitClaims").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == claim).GetProperty("progress");
            async Task<string[]> Queue(string actor, string path) => [.. (await Ok(actor, path)).GetProperty("claims").EnumerateArray()
                .Where(x => x.GetProperty("caseId").GetString() == caseId)
                .Select(x => $"{x.GetProperty("state").GetString()}:{x.GetProperty("who").GetString() ?? "-"}")];

            // Both queues show the claims of the case and who acts next.
            Check((await Queue(biller, "/api/workspace/claims")).SequenceEqual(["ready:supervisor", "ready:supervisor", "held:coordinator"]),
                "The biller's queue is wrong.");
            Check((await Queue(reviewer, "/api/workspace/claims/review")).Length == 3, "The supervisor's queue is wrong.");
            Check(!(await Queue(stranger, "/api/workspace/claims/review")).Any(), "A supervisor without the case saw its claims.");
            await Forbidden(biller, "/api/workspace/claims/review");
            Check((await Ok(reviewer, page)).GetProperty("actingAs").GetString() == "supervisor", "The supervisor cannot read the claims.");
            await Forbidden(stranger, page);

            // Only a supervisor with the billing review of the case approves, and never one who recorded the visit.
            await Forbidden(biller, steps, Step(NewId(), first, "approval"));
            await Forbidden(stranger, steps, Step(NewId(), first, "approval"));
            await host.ConflictAsync("claim_reviewer_not_independent", twin, steps, Step(NewId(), first, "approval"));
            await host.ConflictAsync("claim_held", reviewer, steps, Step(NewId(), held, "approval"));
            await Invalid(reviewer, steps, Step(NewId(), NewId(), "approval"));
            await Invalid(reviewer, steps, Step("short", first, "approval"));
            await host.ConflictAsync("claim_not_approved", biller, steps, Step(NewId(), first, "release"));
            await Forbidden(reviewer, steps, Step(NewId(), first, "release"));
            var approval = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, steps, Step(approval, first, "approval", "Checked against the note"));
            await host.ConflictAsync("claim_step_reused", reviewer, steps, Step(approval, first, "approval", "Another note for it"));
            await host.ConflictAsync("claim_approved", reviewer, steps, Step(NewId(), first, "approval"));
            var progress = await Progress(biller, first);
            Check(progress.GetProperty("state").GetString() == "approved" && progress.GetProperty("who").GetString() == "biller" &&
                progress.GetProperty("approval").GetProperty("amount").GetDecimal() == 87.13m, $"The approval is wrong: {progress}");

            // A change after the approval needs a new one: the child moved, so the second visit loses the modifier.
            await Ok(reviewer, steps, Step(NewId(), second, "approval"));
            await Execute(admin, $$"""
                INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                VALUES ('AGY-A','{{NewId()}}','{{caseId}}','address','child','new','{{Day(-79)}}',
                    jsonb_build_object('street','4 Synthetic Way','city','New York','state','NY','postalCode','10001'),'Synthetic test','{{coordinator}}',now())
                """);
            progress = await Progress(biller, second);
            Check(progress.GetProperty("state").GetString() == "changed" && progress.GetProperty("who").GetString() == "supervisor",
                $"The change is not shown: {progress}");
            await host.ConflictAsync("claim_changed_since_approval", biller, steps, Step(NewId(), second, "release"));
            await host.ConflictAsync("claim_not_released", biller, steps, Step(NewId(), second, "submission", null, Day(-1), "SYN-CLM-1"));
            await Ok(reviewer, steps, Step(NewId(), second, "approval"));
            Check((await Progress(biller, second)).GetProperty("approval").GetProperty("amount").GetDecimal() == 83.78m,
                "The new approval does not fix the new amount.");

            // The biller releases once. A released claim is neither approved again nor withdrawn.
            var release = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, steps, Step(release, first, "release"));
            await host.ConflictAsync("claim_released", biller, steps, Step(NewId(), first, "release"));
            await host.ConflictAsync("claim_released", reviewer, steps, Step(NewId(), first, "approval"));
            await host.ConflictAsync("claim_released", biller, $"{page}/visits/{first}/withdrawal", new { reason = "Opened by mistake today" });

            // The submission made outside EISC: its day and a claim reference used once.
            await Invalid(biller, steps, Step(NewId(), first, "submission", null, Day(1), "SYN-CLM-1"));
            await Invalid(biller, steps, Step(NewId(), first, "submission", null, Day(-1), "no"));
            await Invalid(biller, steps, Step(NewId(), first, "submission", null, Day(-1)));
            var submission = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, steps, Step(submission, first, "submission", null, Day(0), "SYN-CLM-1"));
            await host.ConflictAsync("claim_submitted", biller, steps, Step(NewId(), first, "submission", null, Day(0), "SYN-CLM-2"));
            await Ok(biller, steps, Step(NewId(), second, "release"));
            await host.ConflictAsync("claim_reference_used", biller, steps, Step(NewId(), second, "submission", null, Day(0), "SYN-CLM-1"));
            progress = await Progress(reviewer, first);
            Check(progress.GetProperty("state").GetString() == "submitted" &&
                progress.GetProperty("submission").GetProperty("reference").GetString() == "SYN-CLM-1", $"The submission is wrong: {progress}");
            Check((await Queue(biller, "/api/workspace/claims")).SequenceEqual(["submitted:biller", "released:biller", "held:coordinator"]),
                "The biller's queue does not follow the steps.");

            // The reviewer export holds every step.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M26-CLAIM-STEPS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "claim_step").Length == 6, "The export does not hold every claim step.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("claim_case_closed", biller, steps, Step(NewId(), second, "submission", null, Day(0), "SYN-CLM-3"));
            foreach (var change in new[] { "UPDATE claim_step SET note=note", "DELETE FROM claim_step", "TRUNCATE claim_step" })
                await Reject<PostgresException>(() => Execute(admin, change));
            await Execute(admin, "SELECT set_config('eisc.m26_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m26_saved_agency'),false)");
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','claim_step','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_claims_step(text,text,jsonb)','EXECUTE')
                    AND has_function_privilege('eisc_runtime','eisc_claims_queue(text,text)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_claims_step(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_claim_progress(text,text,text,text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('claim_approval','claim_release','claim_submission')
                    AND target_kind='claim_step') = (SELECT count(*) FROM claim_step)
                """), "The audit history does not match the claim steps.");
            Console.WriteLine("M26_CLAIM_STEPS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
