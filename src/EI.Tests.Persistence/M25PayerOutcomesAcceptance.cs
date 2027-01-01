using System.Net;
using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string PayerOutcomePath = "/api/workspace/billing/payer-outcomes";

    // Part 3 of M25: the biller records the payer's decision on a received delivery. A rejection or denial keeps the
    // payer's reason codes and wording, names who must supply what is missing, and stops a new delivery until the
    // correction is recorded. A Medicaid denial moves the day to municipal escrow only through a route review.
    private static async Task VerifyM25PayerOutcomesAsync(NpgsqlConnection admin, string password)
    {
        const string manager = "M25-PO-ADMIN", reviewer = "M25-PO-SUPERVISOR", coordinator = "M25-PO-COORDINATOR",
            biller = "M25-PO-BILLER", billed = "M25-PO-CASE", service = "M25-PO-SC";
        static string NewId() => Guid.NewGuid().ToString("N");

        await using var host = await BrowserHost.StartAsync(password,
            [(manager, "admin"), (reviewer, "supervisor"), (coordinator, "coordinator"), (biller, "biller")],
            () => Execute(admin, $"""
                SELECT set_config('eisc.agency_id','AGY-A',true);
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                VALUES('AGY-A','M25-PO-CHILD','child',true,'Outcome Example','2025-04-01','TEST',now());
                INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{billed}','child_id','M25-PO-CHILD',
                    'ei_number','M25-300','assigned_coordinator_id','{coordinator}'))).* FROM "case" c WHERE c.id='DEMO-001';
                INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','M25-PO-PLAN','case_id','{billed}'))).*
                    FROM plan p WHERE p.id='IFSP-001';
                INSERT INTO service SELECT (jsonb_populate_record(v,jsonb_build_object('id','{service}','case_id','{billed}',
                    'plan_id','M25-PO-PLAN','authorization_id',NULL,'authorization_version',NULL))).* FROM service v WHERE v.id='SVC-SC-001';
                INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('id','M25-PO-AUTH',
                    'service_id','{service}','start_date','2026-10-01'))).* FROM "authorization" z WHERE z.id='AUTH-SC-001';
                UPDATE service SET authorization_id='M25-PO-AUTH',authorization_version=1 WHERE id='{service}';
                INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                VALUES('AGY-A','25250000000000000000000000000003','{billed}','insurance','25250000000000000000000000000003','new',
                    '2026-10-01',jsonb_build_object('coverage','medicaid'),'Synthetic test','{coordinator}',now());
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','M25-PO-BILLER-CASE','{billed}','{biller}','biller','billing',now()-interval '1 day',
                        '{manager}','TEST',now()-interval '1 day'),
                    ('AGY-A','M25-PO-REVIEW-CASE','{billed}','{reviewer}','supervisor','billing_review',now()-interval '1 day',
                        '{manager}','TEST',now()-interval '1 day');
                INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                    source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
                SELECT agency_id,x.id,'{billed}',kind,'{coordinator}',channel,x.s,x.s+interval '9 minutes',
                    confirmed_facts,source_blob_id,x.s,clock_timestamp(),created_by,clock_timestamp()
                FROM event CROSS JOIN (VALUES ('M25-PO-A',timestamptz '2026-10-19T15:02:00Z'),
                    ('M25-PO-B',timestamptz '2026-10-20T15:02:00Z')) x(id,s) WHERE event.id='E01';
                """));

        await host.ExpectAsync(HttpStatusCode.OK, manager, BillingAuthorityPath, new
        {
            id = NewId(), kind = "rendering", accountId = coordinator, startsOn = "2026-10-01",
            reference = "Synthetic enrollment", basis = "invented"
        }, "The coordinator was not enrolled");

        var revenue = new ScopedRevenueRepository(Connection("eisc_m2_probe", password), Agency);
        var supervising = new RepositoryIdentity(Agency, reviewer, "audit");
        var billing = new RepositoryIdentity(Agency, biller, "billing");
        async Task<JsonElement> Decide(int revision, BillingReviewBody body) =>
            JsonSerializer.SerializeToElement(await revenue.DecideBillingReviewAsync(supervising,
                new BillingReviewCommand(billed, NewId(), revision, body)));
        static string Evidence(JsonElement decision) => decision.GetProperty("evidence")[0].GetProperty("id").GetString()!;
        foreach (var call in new[] { "M25-PO-A", "M25-PO-B" })
            await Decide(0, new BillingReviewBody("activity", service, "Synthetic call log", EventId: call));

        async Task<RevenueView> Step(RevenueView line, string operation, string? evidence = null, string? approval = null)
        {
            var result = await revenue.ExecuteStableAsync(billing, new(billed, service, line.LineId, operation,
                line.Revision, NewId(), EvidenceId: evidence, ApprovalId: approval));
            Check(result.Outcome == "Applied" && result.Line.State != "Held",
                $"{operation} of {line.LineId} was refused: {string.Join(",", result.Line.HoldReasons)}");
            return result.Line;
        }
        async Task<RevenueView> Deliver(RevenueView line, string action, string attempt, string? detail = null) =>
            (await revenue.ExecuteAfterSubmissionAsync(billing, new(billed, service, line.LineId, "transfer", line.Revision,
                NewId()), new(action, attempt, action == "send" ? "Synthetic payer portal" : null, detail))).Line;

        // Both days are checked, submitted and delivered.
        async Task<RevenueView> Submitted(int day)
        {
            var line = (await revenue.CalculateDayAsync(billing, billed, service, new DateOnly(2026, 10, day), NewId())).Line;
            foreach (var check in new[] { "credentials", "order", "signatures", "notes" })
                await Decide(line.Revision, new BillingReviewBody("release_check", service, "Synthetic file", LineId: line.LineId,
                    Check: check, Result: "passed"));
            var eligibility = Evidence(await Decide(line.Revision, new BillingReviewBody("eligibility", service,
                "Synthetic claim file", LineId: line.LineId, DuplicateClear: true, TimingClear: true)));
            line = await Step(await Step(line, "validate", eligibility), "release", eligibility);
            var approval = Evidence(await Decide(line.Revision, new BillingReviewBody("submission", service,
                "Synthetic claim file", LineId: line.LineId, ExternalId: $"M25-PO-CLAIM-{day}")));
            line = await Step(line, "submit", eligibility, approval);
            return await Deliver(line, "send", $"M25-PO-DELIVERY-{day}");
        }
        var first = await Submitted(19);
        var second = await Submitted(20);

        object Outcome(string id, string lineId, string attempt, string outcome, string decided = "2026-11-02",
            object? reasons = null, string? responsible = null, string? missing = null, string? corrects = null,
            string? correction = null) =>
            new { id, lineId, attemptId = attempt, outcome, decidedOn = decided, reference = "Synthetic payer notice",
                reasons = reasons ?? Array.Empty<object>(), responsible, missing, corrects, correction };
        var codes = new[] { new { code = "CO-16", text = "Claim/service lacks information  or has submission errors." } };

        // A decision needs a received delivery.
        await host.ConflictAsync("payer_outcome_not_received", biller, PayerOutcomePath,
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "accepted"));
        first = await Deliver(first, "received", "M25-PO-DELIVERY-19", "Synthetic receipt 19");
        second = await Deliver(second, "received", "M25-PO-DELIVERY-20", "Synthetic receipt 20");

        // Only the biller of the case records it, with a protected request and a complete decision.
        var rejection = NewId();
        var rejected = Outcome(rejection, first.LineId, "M25-PO-DELIVERY-19", "rejected", reasons: codes,
            responsible: "coordinator", missing: "The signed note of the call");
        Check((await host.SendAsync("", PayerOutcomePath, rejected)).Status == HttpStatusCode.Unauthorized,
            "An outcome was recorded without sign-in.");
        foreach (var actor in new[] { coordinator, reviewer, manager })
            await host.ExpectAsync(HttpStatusCode.Forbidden, actor, PayerOutcomePath, rejected, actor + " recorded an outcome");
        Check((await host.SendAsync(biller, PayerOutcomePath, rejected, protect: false)).Status == HttpStatusCode.Forbidden,
            "An unprotected outcome was accepted.");
        foreach (var invalid in new[]
        {
            Outcome("not-an-id", first.LineId, "M25-PO-DELIVERY-19", "accepted"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "maybe"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "rejected", responsible: "coordinator", missing: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "denied", reasons: codes, missing: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "accepted", responsible: "biller", missing: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "denied", reasons: codes, responsible: "payroll", missing: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "rejected", reasons: new[] { new { code = " ", text = "x" } },
                responsible: "biller", missing: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "rejected",
                reasons: new[] { new { code = "CO-16", text = "x", extra = "y" } }, responsible: "biller", missing: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "accepted", decided: "2026-10-18"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "accepted", decided: "2099-01-01"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "corrected", correction: "x"),
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "accepted", correction: "x"),
            new { id = NewId(), lineId = first.LineId, attemptId = "M25-PO-DELIVERY-19", outcome = "paid",
                decidedOn = "2026-11-02", reference = "x", amount = 1 }
        })
            await host.ExpectAsync(HttpStatusCode.BadRequest, biller, PayerOutcomePath, invalid, "An invalid outcome was accepted");

        // The rejection keeps the codes and wording as received, and names who must supply what.
        var view = await host.ExpectAsync(HttpStatusCode.OK, biller, PayerOutcomePath, rejected, "The rejection was not recorded");
        await host.ExpectAsync(HttpStatusCode.OK, biller, PayerOutcomePath, rejected, "A repeated outcome failed");
        await host.ConflictAsync("payer_outcome_reused", biller, PayerOutcomePath,
            Outcome(rejection, first.LineId, "M25-PO-DELIVERY-19", "rejected", reasons: codes, responsible: "biller",
                missing: "The signed note of the call"));
        var stored = view.GetProperty("outcomes").EnumerateArray().Single();
        Check(view.GetProperty("resend").GetString() == "blocked" &&
            stored.GetProperty("reasons")[0].GetProperty("text").GetString() == codes[0].text &&
            stored.GetProperty("responsible").GetString() == "coordinator",
            $"The rejection is not kept as received: {view}");

        // No other decision and no new delivery until the correction.
        await host.ConflictAsync("payer_outcome_needs_correction", biller, PayerOutcomePath,
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "paid"));
        await Reject<OperationConflictException>(() => Deliver(first, "send", "M25-PO-DELIVERY-19B"));
        await host.ConflictAsync("payer_outcome_nothing_to_correct", biller, PayerOutcomePath,
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "corrected", corrects: NewId(), correction: "Signed note added"));
        await host.ExpectAsync(HttpStatusCode.BadRequest, biller, PayerOutcomePath,
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "corrected", decided: "2026-11-01", corrects: rejection,
                correction: "Signed note added"), "A correction before the rejection was accepted");
        view = await host.ExpectAsync(HttpStatusCode.OK, biller, PayerOutcomePath,
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "corrected", decided: "2026-11-03", corrects: rejection,
                correction: "The coordinator signed the note of the call"), "The correction was not recorded");
        Check(view.GetProperty("resend").GetString() == "corrected", $"The correction does not allow a new delivery: {view}");
        foreach (var next in new[] { "paid", "corrected" })
            await host.ConflictAsync("payer_outcome_corrected", biller, PayerOutcomePath,
                Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", next, corrects: next == "corrected" ? rejection : null,
                    correction: next == "corrected" ? "Again" : null));

        // The corrected claim is delivered again, and its decisions follow.
        first = await Deliver(first, "send", "M25-PO-DELIVERY-19B");
        await host.ConflictAsync("payer_outcome_not_received", biller, PayerOutcomePath,
            Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19", "accepted"));
        first = await Deliver(first, "received", "M25-PO-DELIVERY-19B", "Synthetic receipt 19B");
        foreach (var (outcome, reasons, responsible) in new[]
        {
            ("accepted", Array.Empty<object>(), (string?)null),
            ("partly_paid", (object[])[new { code = "CO-45", text = "Charge exceeds fee schedule." }], "biller"),
            ("paid", Array.Empty<object>(), null)
        })
            view = await host.ExpectAsync(HttpStatusCode.OK, biller, PayerOutcomePath,
                Outcome(NewId(), first.LineId, "M25-PO-DELIVERY-19B", outcome, decided: "2026-11-10", reasons: reasons,
                    responsible: responsible, missing: responsible is null ? null : "The remaining amount"),
                outcome + " was not recorded");
        Check(view.GetProperty("outcomes").GetArrayLength() == 5 && view.GetProperty("resend").ValueKind == JsonValueKind.Null,
            $"The decisions of the second delivery are wrong: {view}");

        // A Medicaid denial moves the day to municipal escrow only through a route review that names it.
        var denial = NewId();
        await host.ExpectAsync(HttpStatusCode.OK, biller, PayerOutcomePath, Outcome(denial, second.LineId,
            "M25-PO-DELIVERY-20", "denied", reasons: new[] { new { code = "N30", text = "Patient ineligible for this service." } },
            responsible: "coordinator", missing: "Coverage for the service day"), "The denial was not recorded");
        var line = await host.ExpectAsync(HttpStatusCode.OK, biller, "/api/workspace/billing/lines/" + second.LineId, null,
            "The biller could not open the denied line");
        Check(line.GetProperty("authority").GetProperty("route").GetString() == "medicaid" &&
            line.GetProperty("outcomes").GetProperty("routeReviewable").GetBoolean(),
            $"The denied line does not offer a route review: {line.GetProperty("outcomes")}");
        var reviewBody = new BillingReviewBody("route_review", service, "Synthetic denial notice", LineId: second.LineId);
        await Reject<ArgumentException>(() => Decide(second.Revision, reviewBody));
        await Decide(second.Revision, reviewBody with { Note = "Synthetic: the child has no Medicaid coverage on this day" });
        await Reject<OperationConflictException>(() => Decide(second.Revision,
            reviewBody with { Note = "Synthetic: again" }));
        line = await host.ExpectAsync(HttpStatusCode.OK, biller, "/api/workspace/billing/lines/" + second.LineId, null,
            "The biller could not open the reviewed line");
        var outcomes = line.GetProperty("outcomes");
        Check(line.GetProperty("authority").GetProperty("route").GetString() == "municipal_escrow" &&
            outcomes.GetProperty("routeReview").GetProperty("outcomeId").GetString() == denial &&
            !outcomes.GetProperty("routeReviewable").GetBoolean() && outcomes.GetProperty("resend").GetString() == "blocked",
            $"The route review did not move the day: {outcomes}");
        // A route review is never offered to the biller as evidence.
        Check(!line.GetProperty("registeredEvidence").EnumerateArray().Any(e => e.GetProperty("kind").GetString() == "route_review"),
            "The route review is offered as billing evidence.");

        // The records keep their history, are closed to the web service and are in the reviewer export.
        Check(await True(admin, """
            SELECT c.relrowsecurity AND c.relforcerowsecurity
                AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                AND has_function_privilege('eisc_runtime','eisc_billing_payer_outcome_record(text,jsonb)','EXECUTE')
                AND has_function_privilege('eisc_runtime','eisc_billing_line_outcomes(text)','EXECUTE')
                AND NOT has_function_privilege('eisc_runtime','eisc_billing_outcome_view(text,text)','EXECUTE')
                AND NOT has_function_privilege('public','eisc_billing_route_on(text,text,date)','EXECUTE')
            FROM pg_class c WHERE c.oid='billing_payer_outcome'::regclass
            """), "Unexpected privileges on the payer outcomes.");
        foreach (var change in new[] { "UPDATE billing_payer_outcome SET note='x'", "DELETE FROM billing_payer_outcome",
                     "TRUNCATE billing_payer_outcome" })
            await Reject<PostgresException>(() => Execute(admin, change));
        Check(await Count(admin, "SELECT count(*) FROM audit_event WHERE action='billing_payer_outcome' AND target_id IN " +
                $"('{first.LineId}','{second.LineId}')") == 6,
            "The outcomes are not in the audit history.");
        Check(await Count(admin, $"SELECT count(*) FROM eisc_case_export_more('AGY-A','{billed}') " +
                "WHERE section='billing_payer_outcome'") == 6,
            "The reviewer export leaves out the outcomes.");
        Console.WriteLine("M25_PAYER_OUTCOMES_PASS");
    }
}
