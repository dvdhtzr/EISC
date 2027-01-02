using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Rules;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M26 part 4. The biller opens one claim for each delivered visit from a session note. A parent's report is not
    // billable. A visit without a verified session note, or shorter than authorized, is held and names who acts. The
    // modifier applies to an in-person visit in a listed ZIP code and never to coordination or telehealth. Each visit
    // uses one unit of the authorization. Every value is invented.
    private static async Task VerifyM26VisitClaimsAsync(NpgsqlConnection admin, string password)
    {
        const string biller = "M26-VC-BILLER", coordinator = "M26-VC-COORD", reviewer = "M26-VC-REVIEW", manager = "M26-VC-ADMIN",
            outsider = "M26-VC-OUT", caseId = "M26-VC-CASE", child = "M26-VC-CHILD", speech = "M26-VC-SPEECH", auth = "M26-VC-AUTH";
        const string page = $"/api/workspace/cases/{caseId}/claims", claims = page + "/visits",
            delivered = $"/api/workspace/cases/{caseId}/service-visits/delivered",
            documents = $"/api/workspace/cases/{caseId}/documents", authority = "/api/workspace/billing-authority";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m26-visit-claims-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            // The values of this test are in force 60 to 31 days ago, apart from those of the evaluation claims test.
            await using var host = await BrowserHost.StartAsync(password,
                [(biller, "biller"), (coordinator, "coordinator"), (reviewer, "supervisor"), (manager, "admin"), (outsider, "biller")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Remy Visited','2024-05-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M26-VC-100',
                        'referral_date','{{Day(-120)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{biller}}','biller','billing'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M26-VC-PLAN','{{caseId}}',1,now()-interval '90 days','{{Day(-90)}}','{{Day(300)}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,
                        created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M26-VC-PLAN',1,'speech','1x weekly',30,'home','home','accepted_no_first_visit','TEST',now());
                    INSERT INTO "authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                    VALUES ('AGY-A','{{auth}}',1,'{{speech}}','{{Day(-60)}}','{{Day(-31)}}',2,'TEST',now());
                    UPDATE service SET authorization_id='{{auth}}',authorization_version=1 WHERE id='{{speech}}';
                    INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','{{caseId}}','address','child','new','{{Day(-100)}}',
                            jsonb_build_object('street','2 Synthetic Way','city','Bronx','state','NY','postalCode','10451'),'Synthetic test','{{coordinator}}',now()),
                        ('AGY-A','26260000000000000000000000000004','{{caseId}}','insurance','26260000000000000000000000000004','new','{{Day(-100)}}',
                            jsonb_build_object('coverage','medicaid'),'Synthetic test','{{coordinator}}',now());
                    INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,rule_json,created_by,created_at)
                    VALUES ('AGY-A','M26-VC-VISITS',1,'SYNTHETIC','direct_service_rate','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-60)}}','{{Day(-31)}}',
                            '{"currency":"USD","visits":[{"discipline":"speech","mode":"home","amountPerVisit":83.78,"caregiverLogRequired":true},
                              {"discipline":"speech","mode":"telehealth","amountPerVisit":70.00,"caregiverLogRequired":false}]}','TEST',now()),
                        ('AGY-A','M26-VC-MODIFIER',1,'SYNTHETIC','rate_modifier','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-60)}}','{{Day(-31)}}',
                            '{"percent":4,"zipCodes":["10451"],"activities":["speech"],"modes":["home","community"]}','TEST',now());
                    INSERT INTO billing_authority(agency_id,id,kind,name,provider_number,route,account_id,starts_on,ends_on,reference,basis,entered_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','entity','Synthetic Agency','SYN-VC-1',NULL,NULL,'{{Day(-60)}}','{{Day(-31)}}','Synthetic entity','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','agreement',NULL,NULL,NULL,NULL,'{{Day(-60)}}','{{Day(-31)}}','Synthetic agreement','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','enrollment',NULL,NULL,'medicaid',NULL,'{{Day(-60)}}','{{Day(-31)}}','Synthetic enrollment','invented','TEST',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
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
                id = provider, kind = "provider", name = "Synthetic Therapist VC", providerNumber = "SLP-VC-1", discipline = "speech",
                route = (string?)null, accountId = (string?)null, endsId = (string?)null, startsOn = Day(-200), endsOn = (string?)null,
                reference = "Synthetic provider roster", basis = "invented", note = (string?)null
            });
            async Task<string> Delivered(int day, int hour, int minutes, string mode, string note)
            {
                var id = NewId();
                await Ok(coordinator, delivered, new
                {
                    id, serviceId = speech, source = "session_note", visitedOn = Day(day), providerId = provider, startTime = $"{hour:00}:00",
                    minutes, mode, sessionNoteId = note, progress = (string?)null, reportedBy = (string?)null, note = (string?)null
                });
                return id;
            }
            async Task<JsonElement> Claim(string id) =>
                (await Ok(biller, page)).GetProperty("visitClaims").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            static string[] Holds(JsonElement claim) =>
                [.. claim.GetProperty("facts").GetProperty("holds").EnumerateArray().Select(h => h.GetProperty("code").GetString()!)];
            static string Who(JsonElement claim, string code) => claim.GetProperty("facts").GetProperty("holds").EnumerateArray()
                .Single(h => h.GetProperty("code").GetString() == code).GetProperty("who").GetString()!;

            // A full visit at home, with its verified note and caregiver log.
            var fullNote = await File("session_note", "Synthetic session note, full");
            var fullLog = await File("caregiver_log", "Synthetic caregiver log, full");
            var full = await Delivered(-40, 10, 30, "home", fullNote);
            await Ok(coordinator, $"{delivered}/{full}/caregiver-log", new { documentId = fullLog });
            await Verify(fullNote, "session_note");
            await Verify(fullLog, "caregiver_log");
            // A shorter visit whose note is not verified yet, and a visit by video.
            var short_ = await Delivered(-39, 10, 25, "home", await File("session_note", "Synthetic session note, short"));
            var videoNote = await File("session_note", "Synthetic session note, video");
            var video = await Delivered(-38, 10, 30, "telehealth", videoNote);
            await Verify(videoNote, "session_note");
            var reported = NewId();
            await Ok(coordinator, delivered, new
            {
                id = reported, serviceId = speech, source = "parent", visitedOn = Day(-37), providerId = (string?)null, startTime = (string?)null,
                minutes = (int?)null, mode = (string?)null, sessionNoteId = (string?)null, progress = (string?)null,
                reportedBy = "Parent, by phone", note = "The therapist came on Tuesday"
            });

            // Only the biller of the case opens a visit claim.
            foreach (var actor in new[] { outsider, coordinator }) await Forbidden(actor, claims, new { id = NewId(), visitId = full });
            Check((await host.SendAsync(biller, claims, new { id = NewId(), visitId = NewId() })).Status == HttpStatusCode.BadRequest,
                "A claim for an unknown visit was accepted.");
            // A parent's report does not make a visit billable.
            await host.ConflictAsync("visit_not_billable", biller, claims, new { id = NewId(), visitId = reported });

            // The full visit: one claim, the visit rate with the modifier, nothing holds it.
            var fullClaim = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, claims, new { id = fullClaim, visitId = full });
            await host.ConflictAsync("visit_claimed", biller, claims, new { id = NewId(), visitId = full });
            await host.ConflictAsync("visit_claim_reused", biller, claims, new { id = fullClaim, visitId = video });
            var claim = await Claim(fullClaim);
            var facts = claim.GetProperty("facts");
            Check(Holds(claim).Length == 0 && facts.GetProperty("amount").GetDecimal() == ClaimRateRules.WithModifier(83.78m, 4m) &&
                facts.GetProperty("amount").GetDecimal() == 87.13m && facts.GetProperty("modifier").GetProperty("applies").GetBoolean() &&
                facts.GetProperty("provider").GetProperty("enrolled").GetBoolean(), $"The full visit is claimed wrongly: {claim}");

            // The shorter visit is held, not paid less; so is a note not yet verified, and a missing caregiver log.
            var shortClaim = NewId();
            await Ok(biller, claims, new { id = shortClaim, visitId = short_ });
            claim = await Claim(shortClaim);
            Check(Holds(claim).SequenceEqual(["visit_shorter_than_authorized", "session_note_not_verified", "caregiver_log_required"]) &&
                Who(claim, "visit_shorter_than_authorized") == "coordinator" && Who(claim, "session_note_not_verified") == "supervisor" &&
                claim.GetProperty("facts").GetProperty("amount").GetDecimal() == 87.13m, $"The short visit is not held: {claim}");

            // The video visit: no modifier, another place than the plan, and past the two units of the authorization.
            var videoClaim = NewId();
            await Ok(biller, claims, new { id = videoClaim, visitId = video });
            claim = await Claim(videoClaim);
            Check(Holds(claim).SequenceEqual(["authorization_units_used", "visit_place_differs"]) &&
                claim.GetProperty("facts").GetProperty("amount").GetDecimal() == 70.00m &&
                !claim.GetProperty("facts").GetProperty("modifier").GetProperty("applies").GetBoolean(), $"The video visit is wrong: {claim}");
            Check(await True(admin, """
                SELECT eisc_claim_modifier(rule_json,'service_coordination',ARRAY['home'],'10451') IS NULL
                    AND eisc_claim_modifier(rule_json,'speech',ARRAY['home'],'10451')=4
                FROM policy_rule WHERE id='M26-VC-MODIFIER'
                """), "The modifier covered coordination.");

            // Withdrawing the short visit's claim gives its unit back to the video visit.
            string Withdrawal(string id) => $"{claims}/{id}/withdrawal";
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, Withdrawal(shortClaim), new { reason = "Opened before the note was checked" });
            await host.ConflictAsync("visit_claim_withdrawn", biller, Withdrawal(shortClaim), new { reason = "Another reason for it" });
            Check(Holds(await Claim(videoClaim)).SequenceEqual(["visit_place_differs"]), "The unit did not come back.");
            await Ok(biller, claims, new { id = NewId(), visitId = short_ });

            // A visit withdrawn after its claim holds the claim; a withdrawn visit cannot be claimed.
            await Ok(coordinator, $"{delivered}/{video}/withdrawal", new { reason = "Entered on the wrong child" });
            Check(Holds(await Claim(videoClaim))[0] == "delivered_visit_withdrawn", "A withdrawn visit does not hold its claim.");
            await Ok(biller, Withdrawal(videoClaim), new { reason = "The visit was withdrawn" });
            await host.ConflictAsync("delivered_visit_voided", biller, claims, new { id = NewId(), visitId = video });
            var visits = (await Ok(biller, page)).GetProperty("visits");
            Check(visits.GetArrayLength() == 4 && visits.EnumerateArray().Single(v => v.GetProperty("id").GetString() == full)
                .GetProperty("claimId").GetString() == fullClaim, $"The visits are shown wrongly: {visits}");

            // The reviewer export holds every visit claim and withdrawal.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M26-VISIT-CLAIMS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "visit_claim").Length == 4 && SectionIds(exported, "visit_claim_void").Length == 2,
                "The export does not hold every visit claim.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("claim_case_closed", biller, claims, new { id = NewId(), visitId = reported });
            foreach (var change in new[] { "UPDATE visit_claim SET opened_by=opened_by", "DELETE FROM visit_claim_void", "TRUNCATE visit_claim" })
                await Reject<PostgresException>(() => Execute(admin, change));
            await Execute(admin, "SELECT set_config('eisc.m26_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m26_saved_agency'),false)");
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','visit_claim','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','visit_claim_void','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_claims_'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND NOT has_function_privilege('eisc_runtime','eisc_visit_claim_facts(text,text,text,text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE action IN ('visit_claim_opened','visit_claim_withdrawn') AND target_kind='visit_claim')
                    = (SELECT count(*) FROM visit_claim)+(SELECT count(*) FROM visit_claim_void)
                """), "The audit history does not match the visit claims.");
            Console.WriteLine("M26_VISIT_CLAIMS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
