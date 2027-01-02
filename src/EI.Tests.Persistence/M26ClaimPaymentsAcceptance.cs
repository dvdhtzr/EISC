using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // M26 part 5, second half. After the submission of a claim, its biller records the payer's decisions with their reason
    // codes as received. A rejected or denied claim takes nothing more until its correction. A remittance counts only once
    // an independent supervisor with the billing review confirms it, and then it is matched to a bank deposit on its route
    // with the remittances of coordination lines. The filing limit holds a claim that was not submitted in time, until the
    // biller records relief once. Every value is invented.
    private static async Task VerifyM26ClaimPaymentsAsync(NpgsqlConnection admin, string password)
    {
        const string biller = "M26-CP-BILLER", coordinator = "M26-CP-COORD", reviewer = "M26-CP-REVIEW", twin = "M26-CP-TWIN",
            stranger = "M26-CP-STRANGER", manager = "M26-CP-ADMIN", caseId = "M26-CP-CASE", child = "M26-CP-CHILD",
            speech = "M26-CP-SPEECH", auth = "M26-CP-AUTH";
        const string page = $"/api/workspace/cases/{caseId}/claims", steps = page + "/steps", payments = page + "/payments",
            delivered = $"/api/workspace/cases/{caseId}/service-visits/delivered",
            documents = $"/api/workspace/cases/{caseId}/documents", authority = "/api/workspace/billing-authority",
            deposits = "/api/workspace/billing/deposits";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m26-claim-payments-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            // The values of this test are in force 1000 to 971 days ago, apart from those of the other claim tests and from the
            // fixed days of the M25 filing limits. A filing limit of 90 days is in force for the days 1000 to 991 ago only, so a
            // claim for one of them is late.
            await using var host = await BrowserHost.StartAsync(password,
                [(biller, "biller"), (coordinator, "coordinator"), (reviewer, "supervisor"), (twin, "supervisor"), (stranger, "supervisor"),
                    (manager, "admin")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'Rowan Remitted','2023-01-06','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}','ei_number','M26-CP-100',
                        'referral_date','{{Day(-1200)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),('{{biller}}','biller','billing'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{reviewer}}','supervisor','billing_review'),('{{twin}}','supervisor','billing_review')) a(account,role,scope);
                    -- The account change is checked against the agency of the session. The twin is the biller under another account.
                    SELECT set_config('eisc.agency_id','AGY-A',false);
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{biller}}') WHERE id='{{twin}}';
                    INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT agency_id,'M26-CP-PLAN','{{caseId}}',1,now()-interval '1100 days','{{Day(-1100)}}','{{Day(300)}}',document_blob_id,'TEST',now()
                    FROM plan WHERE id='IFSP-001';
                    INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,
                        created_by,created_at)
                    VALUES ('AGY-A','{{speech}}','{{caseId}}','M26-CP-PLAN',1,'speech','1x weekly',30,'home','home','accepted_no_first_visit','TEST',now());
                    INSERT INTO "authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                    VALUES ('AGY-A','{{auth}}',1,'{{speech}}','{{Day(-1000)}}','{{Day(-971)}}',6,'TEST',now());
                    UPDATE service SET authorization_id='{{auth}}',authorization_version=1 WHERE id='{{speech}}';
                    INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','{{caseId}}','address','child','new','{{Day(-1100)}}',
                            jsonb_build_object('street','5 Synthetic Way','city','Bronx','state','NY','postalCode','10451'),'Synthetic test','{{coordinator}}',now()),
                        ('AGY-A','26260000000000000000000000000006','{{caseId}}','insurance','26260000000000000000000000000006','new','{{Day(-1100)}}',
                            jsonb_build_object('coverage','medicaid'),'Synthetic test','{{coordinator}}',now());
                    INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,rule_json,created_by,created_at)
                    VALUES ('AGY-A','M26-CP-VISITS',1,'SYNTHETIC','direct_service_rate','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-1000)}}','{{Day(-971)}}',
                            '{"currency":"USD","visits":[{"discipline":"speech","mode":"home","amountPerVisit":83.78,"caregiverLogRequired":false}]}','TEST',now()),
                        ('AGY-A','M26-CP-MODIFIER',1,'SYNTHETIC','rate_modifier','SYNTHETIC-NOT-AUTHORITATIVE','NYC row','{{Day(-1000)}}','{{Day(-971)}}',
                            '{"percent":4,"zipCodes":["10451"],"activities":["speech"],"modes":["home","community"]}','TEST',now()),
                        ('AGY-A','M26-CP-FILING',1,'SYNTHETIC','claim_filing_limit','SYNTHETIC-NOT-AUTHORITATIVE','Timely filing','{{Day(-1000)}}','{{Day(-991)}}',
                            '{"calendar_days":90,"relief_days":30}','TEST',now());
                    INSERT INTO billing_authority(agency_id,id,kind,name,provider_number,route,account_id,starts_on,ends_on,reference,basis,entered_by,created_at)
                    VALUES ('AGY-A','{{NewId()}}','entity','Synthetic Agency','SYN-CP-1',NULL,NULL,'{{Day(-1000)}}','{{Day(-971)}}','Synthetic entity','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','agreement',NULL,NULL,NULL,NULL,'{{Day(-1000)}}','{{Day(-971)}}','Synthetic agreement','invented','TEST',now()),
                        ('AGY-A','{{NewId()}}','enrollment',NULL,NULL,'medicaid',NULL,'{{Day(-1000)}}','{{Day(-971)}}','Synthetic enrollment','invented','TEST',now());
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(string actor, string path, object body) =>
                Check((await host.SendAsync(actor, path, body)).Status == HttpStatusCode.BadRequest, "An invalid record was accepted: " + JsonSerializer.Serialize(body));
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
            var provider = NewId();
            await Ok(manager, authority, new
            {
                id = provider, kind = "provider", name = "Synthetic Therapist CP", providerNumber = "SLP-CP-1", discipline = "speech",
                route = (string?)null, accountId = (string?)null, endsId = (string?)null, startsOn = Day(-1200), endsOn = (string?)null,
                reference = "Synthetic provider roster", basis = "invented", note = (string?)null
            });
            async Task<string> Claim(int day)
            {
                var note = await File("session_note", $"Synthetic session note, day {day}");
                using (var response = await host.RequestAsync(reviewer, $"{documents}/{note}/original"))
                    Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
                var state = (await Ok(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == note).GetProperty("state").GetString();
                await Ok(reviewer, $"{documents}/{note}/reviews",
                    new { id = NewId(), state, decision = "verified", kind = "session_note", requestId = (string?)null, finding = "Compared with the original" });
                var visit = NewId();
                await Ok(coordinator, delivered, new
                {
                    id = visit, serviceId = speech, source = "session_note", visitedOn = Day(day), providerId = provider, startTime = "10:00",
                    minutes = 30, mode = "home", sessionNoteId = note, progress = (string?)null, reportedBy = (string?)null, note = (string?)null
                });
                var claim = NewId();
                await Ok(biller, page + "/visits", new { id = claim, visitId = visit });
                return claim;
            }
            var late = await Claim(-995);
            var paid = await Claim(-980);
            var partly = await Claim(-979);
            var open = await Claim(-978);

            object Step(string claim, string step, string? reference = null) => new
            {
                id = NewId(), kind = "visit", claimId = claim, step, note = (string?)null,
                submittedOn = reference is null ? null : Day(0), reference
            };
            object Outcome(string id, string claim, string outcome, object[]? reasons = null, string? responsible = null, string? missing = null,
                string decidedOn = "") => new
                {
                    kind = "outcome", id, claimKind = "visit", claimId = claim, outcome, decidedOn = decidedOn == "" ? Day(0) : decidedOn,
                    reference = "SYN-PAYER-" + id[..6], reasons = reasons ?? [], responsible, missing, note = (string?)null
                };
            object Remittance(string id, string claim, decimal amount, string reference) => new
            {
                kind = "remittance", id, claimKind = "visit", claimId = claim, paidOn = Day(0), amount, allowed = amount, reference, note = (string?)null
            };
            object Confirmation(string id, string claim, string remittanceId, string source = "Synthetic remittance advice") => new
            {
                kind = "confirmation", id, claimKind = "visit", claimId = claim, remittanceId, sourceReference = source, note = (string?)null
            };
            object Relief(string id, string claim, string noticeSentOn) => new
            {
                kind = "relief", id, claimKind = "visit", claimId = claim, documentation = "Synthetic delay in the provider's note",
                noticeSentOn, acknowledgedOn = Day(-1), acknowledgment = "SYN-ACK-1", note = (string?)null
            };
            async Task<JsonElement> Progress(string actor, string claim) => (await Ok(actor, page)).GetProperty("visitClaims").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == claim).GetProperty("progress");
            async Task Expect(string claim, string state, string? who)
            {
                var progress = await Progress(biller, claim);
                Check(progress.GetProperty("state").GetString() == state && (progress.GetProperty("who").ValueKind == JsonValueKind.Null
                    ? null : progress.GetProperty("who").GetString()) == who, $"Expected {state} by {who}: {progress}");
            }
            var rejected = new object[] { new { code = "CO-16", text = "Claim lacks information needed for adjudication" } };

            // A claim for a day past its filing limit is held until the biller records relief once.
            await Expect(late, "late", "biller");
            Check((await Progress(biller, late)).GetProperty("filing").GetProperty("holds")[0].GetString() == "filing_limit_passed",
                "The filing limit does not hold the late claim.");
            await host.ConflictAsync("filing_limit_passed", reviewer, steps, Step(late, "approval"));
            await Forbidden(reviewer, payments, Relief(NewId(), late, Day(-970)));
            await Forbidden(stranger, payments, Relief(NewId(), late, Day(-970)));
            await Invalid(biller, payments, Relief(NewId(), late, Day(-996)));
            await host.ConflictAsync("filing_limit_unknown", biller, payments, Relief(NewId(), paid, Day(-970)));
            var relief = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, payments, Relief(relief, late, Day(-970)));
            await host.ConflictAsync("claim_payment_reused", biller, payments, Relief(relief, late, Day(-969)));
            await host.ConflictAsync("filing_relief_recorded", biller, payments, Relief(NewId(), late, Day(-970)));
            await Expect(late, "ready", "supervisor");
            Check((await Progress(biller, late)).GetProperty("filing").GetProperty("limit").GetString() == Day(29),
                "Relief does not give 30 days after its acknowledgment.");

            // Everything else follows the submission.
            await host.ConflictAsync("claim_not_submitted", biller, payments, Outcome(NewId(), paid, "accepted"));
            foreach (var (claim, reference) in new[] { (paid, "SYN-CP-10"), (partly, "SYN-CP-11"), (open, "SYN-CP-12") })
            {
                await Ok(reviewer, steps, Step(claim, "approval"));
                await Ok(biller, steps, Step(claim, "release"));
                await Ok(biller, steps, Step(claim, "submission", reference));
            }
            await Expect(paid, "submitted", "biller");
            await host.ConflictAsync("filing_relief_submitted", biller, payments, Relief(NewId(), paid, Day(-970)));

            // The payer's decisions, with their codes as received. A rejection names who must supply what is missing.
            await Invalid(biller, payments, Outcome(NewId(), paid, "rejected"));
            await Invalid(biller, payments, Outcome(NewId(), paid, "accepted", rejected, "coordinator", "The note"));
            await Invalid(biller, payments, Outcome(NewId(), paid, "accepted", decidedOn: Day(1)));
            await Invalid(biller, payments, Outcome(NewId(), paid, "accepted", decidedOn: Day(-1)));
            await Invalid(biller, payments, new { kind = "refund", id = NewId(), claimKind = "visit", claimId = paid });
            await Forbidden(reviewer, payments, Outcome(NewId(), paid, "accepted"));
            var rejection = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await Ok(biller, payments, Outcome(rejection, paid, "rejected", rejected, "coordinator", "The signed session note"));
            await host.ConflictAsync("claim_payment_reused", biller, payments, Outcome(rejection, paid, "denied", rejected, "biller", "A new form"));
            await Expect(paid, "needs_correction", "biller");
            await host.ConflictAsync("payer_outcome_needs_correction", biller, payments, Outcome(NewId(), paid, "paid"));
            await host.ConflictAsync("claim_no_payment_decision", biller, payments, Remittance(NewId(), paid, 87.13m, "SYN-RA-10"));
            object Correction(string corrects) => new
            {
                kind = "correction", id = NewId(), claimKind = "visit", claimId = paid, corrects, correction = "Sent the signed session note",
                decidedOn = Day(0), reference = "SYN-CORR-1", note = (string?)null
            };
            await host.ConflictAsync("payer_outcome_nothing_to_correct", biller, payments, Correction(NewId()));
            await Ok(biller, payments, Correction(rejection));
            await Expect(paid, "submitted", "biller");
            await Ok(biller, payments, Outcome(NewId(), paid, "paid"));

            // A remittance counts only once a supervisor who did not post it confirms it.
            await Invalid(biller, payments, Remittance(NewId(), paid, 87.125m, "SYN-RA-10"));
            await Forbidden(reviewer, payments, Remittance(NewId(), paid, 87.13m, "SYN-RA-10"));
            var remitted = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(biller, payments, Remittance(remitted, paid, 87.13m, "SYN-RA-10"));
            await Expect(paid, "remittance_recorded", "supervisor");
            await Ok(biller, payments, Outcome(NewId(), partly, "partly_paid",
                [new { code = "CO-45", text = "Charge exceeds the fee schedule" }], "biller", "Nothing; the balance is written off"));
            await host.ConflictAsync("remittance_reference_used", biller, payments, Remittance(NewId(), partly, 50m, "SYN-RA-10"));
            await Forbidden(biller, payments, Confirmation(NewId(), paid, remitted));
            await Forbidden(stranger, payments, Confirmation(NewId(), paid, remitted));
            await host.ConflictAsync("claim_reviewer_not_independent", twin, payments, Confirmation(NewId(), paid, remitted));
            await Invalid(reviewer, payments, Confirmation(NewId(), partly, remitted));
            var confirmation = NewId();
            for (var attempt = 0; attempt < 2; attempt++) await Ok(reviewer, payments, Confirmation(confirmation, paid, remitted));
            await host.ConflictAsync("remittance_confirmed", reviewer, payments, Confirmation(NewId(), paid, remitted, "Another advice"));
            await Expect(paid, "paid", null);
            var partial = NewId();
            await Ok(biller, payments, Remittance(partial, partly, 50m, "SYN-RA-11"));
            await Ok(reviewer, payments, Confirmation(NewId(), partly, partial));
            var money = (await Progress(biller, partly)).GetProperty("payments");
            Check(money.GetProperty("paid").GetDecimal() == 50m && money.GetProperty("outstanding").GetDecimal() == 37.13m,
                $"The partial payment is wrong: {money}");
            await Expect(partly, "submitted", "biller");

            // Confirmed claim remittances are matched to a deposit on their route, with those of coordination lines.
            var list = await Ok(biller, deposits);
            var waiting = list.GetProperty("remittances").EnumerateArray().Where(x => x.GetProperty("caseId").GetString() == caseId).ToArray();
            Check(waiting.Length == 2 && waiting.All(x => x.GetProperty("claimKind").GetString() == "visit" &&
                x.GetProperty("route").GetString() == "medicaid"), $"The claim remittances are not waiting for a deposit: {list}");
            await Forbidden(reviewer, deposits);
            var escrow = NewId();
            await Ok(biller, deposits, new
            {
                kind = "deposit", id = escrow, depositedOn = Day(0), amount = 87.13m, route = "municipal_escrow",
                bankReference = "SYN-BANK-CP-E", note = (string?)null
            });
            await host.ConflictAsync("deposit_route_differs", biller, deposits,
                new { kind = "match", id = NewId(), depositId = escrow, evidenceIds = new[] { remitted } });
            var deposit = NewId();
            await Ok(biller, deposits, new
            {
                kind = "deposit", id = deposit, depositedOn = Day(0), amount = 137.13m, route = "medicaid", bankReference = "SYN-BANK-CP-M",
                note = (string?)null
            });
            var match = NewId();
            JsonElement matched = default;
            for (var attempt = 0; attempt < 2; attempt++)
                matched = await Ok(biller, deposits, new { kind = "match", id = match, depositId = deposit, evidenceIds = new[] { remitted, partial } });
            Check(matched.GetProperty("status").GetString() == "matched" && matched.GetProperty("matches").GetArrayLength() == 2,
                $"The deposit is not matched: {matched}");
            await host.ConflictAsync("deposit_match_reused", biller, deposits,
                new { kind = "match", id = match, depositId = deposit, evidenceIds = new[] { remitted } });
            await host.ConflictAsync("deposit_matched", biller, deposits,
                new { kind = "match", id = NewId(), depositId = deposit, evidenceIds = new[] { remitted } });
            Check((await Progress(reviewer, paid)).GetProperty("payments").GetProperty("remittances")[0].GetProperty("deposit")
                .GetProperty("bankReference").GetString() == "SYN-BANK-CP-M", "The claim does not show its deposit.");

            // The reviewer export holds every record.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M26-CLAIM-PAYMENTS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, count) in new[] { ("claim_payer_outcome", 4), ("claim_remittance", 2), ("claim_remittance_confirmation", 2),
                ("claim_filing_relief", 1), ("claim_deposit_match", 2) })
                Check(SectionIds(exported, section).Length == count, $"The export does not hold every {section}.");

            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("claim_case_closed", biller, payments, Outcome(NewId(), open, "accepted"));
            foreach (var table in new[] { "claim_payer_outcome", "claim_remittance", "claim_remittance_confirmation", "claim_filing_relief",
                "claim_deposit_match" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            await Execute(admin, "SELECT set_config('eisc.m26_saved_agency',coalesce(current_setting('eisc.agency_id',true),''),false), " +
                "set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(admin, "SELECT eisc_verify_audit_chain()"), "The audit chain does not verify.");
            await Execute(admin, "SELECT set_config('eisc.agency_id',current_setting('eisc.m26_saved_agency'),false)");
            Check(await True(admin, """
                SELECT NOT has_table_privilege('eisc_runtime','claim_payer_outcome','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','claim_remittance','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','claim_remittance_confirmation','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','claim_filing_relief','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','claim_deposit_match','SELECT,INSERT,UPDATE,DELETE')
                    AND has_function_privilege('eisc_runtime','eisc_claims_payment(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('public','eisc_claims_payment(text,text,jsonb)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_claim_payments(text,text,text)','EXECUTE')
                    AND NOT has_function_privilege('eisc_runtime','eisc_billing_claim_remittances(text)','EXECUTE')
                """), "Unexpected privileges.");
            Check(await True(admin, """
                SELECT (SELECT count(*) FROM audit_event WHERE target_kind='claim_payment') =
                    (SELECT count(*) FROM claim_payer_outcome)+(SELECT count(*) FROM claim_remittance)
                    +(SELECT count(*) FROM claim_remittance_confirmation)+(SELECT count(*) FROM claim_filing_relief)
                """), "The audit history does not match the claim payments.");
            Console.WriteLine("M26_CLAIM_PAYMENTS_PASS");
        }
        finally
        {
            if (Directory.Exists(blobs)) Directory.Delete(blobs, recursive: true);
        }
    }
}
