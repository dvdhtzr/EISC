using System.Net;
using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string DepositPath = "/api/workspace/billing/deposits";

    // Part 4 of M25: the biller records each bank deposit and matches it to confirmed remittances. A remittance
    // belongs to one deposit at most, and a deposit is matched only when its remittances add up to its amount.
    private static async Task VerifyM25DepositsAsync(NpgsqlConnection admin, string password)
    {
        const string manager = "M25-DP-ADMIN", reviewer = "M25-DP-SUPERVISOR", coordinator = "M25-DP-COORDINATOR",
            biller = "M25-DP-BILLER", billed = "M25-DP-CASE", service = "M25-DP-SC";
        static string NewId() => Guid.NewGuid().ToString("N");

        await using var host = await BrowserHost.StartAsync(password,
            [(manager, "admin"), (reviewer, "supervisor"), (coordinator, "coordinator"), (biller, "biller")],
            () => Execute(admin, $"""
                SELECT set_config('eisc.agency_id','AGY-A',true);
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                VALUES('AGY-A','M25-DP-CHILD','child',true,'Deposit Example','2025-05-01','TEST',now());
                INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{billed}','child_id','M25-DP-CHILD',
                    'ei_number','M25-400','assigned_coordinator_id','{coordinator}'))).* FROM "case" c WHERE c.id='DEMO-001';
                INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','M25-DP-PLAN','case_id','{billed}'))).*
                    FROM plan p WHERE p.id='IFSP-001';
                INSERT INTO service SELECT (jsonb_populate_record(v,jsonb_build_object('id','{service}','case_id','{billed}',
                    'plan_id','M25-DP-PLAN','authorization_id',NULL,'authorization_version',NULL))).* FROM service v WHERE v.id='SVC-SC-001';
                INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('id','M25-DP-AUTH',
                    'service_id','{service}','start_date','2026-10-01'))).* FROM "authorization" z WHERE z.id='AUTH-SC-001';
                UPDATE service SET authorization_id='M25-DP-AUTH',authorization_version=1 WHERE id='{service}';
                INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                VALUES('AGY-A','25250000000000000000000000000004','{billed}','insurance','25250000000000000000000000000004','new',
                    '2026-10-01',jsonb_build_object('coverage','medicaid'),'Synthetic test','{coordinator}',now());
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','M25-DP-BILLER-CASE','{billed}','{biller}','biller','billing',now()-interval '1 day',
                        '{manager}','TEST',now()-interval '1 day'),
                    ('AGY-A','M25-DP-REVIEW-CASE','{billed}','{reviewer}','supervisor','billing_review',now()-interval '1 day',
                        '{manager}','TEST',now()-interval '1 day');
                INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                    source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
                SELECT agency_id,'M25-DP-'||d,'{billed}',kind,'{coordinator}',channel,x.s,x.s+interval '9 minutes',
                    confirmed_facts,source_blob_id,x.s,clock_timestamp(),created_by,clock_timestamp()
                FROM event CROSS JOIN (VALUES (21),(22),(23)) v(d)
                CROSS JOIN LATERAL (SELECT timestamptz '2026-10-01T15:02:00Z'+(v.d-1)*interval '1 day' AS s) x WHERE event.id='E01';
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
        foreach (var day in new[] { 21, 22, 23 })
            await Decide(0, new BillingReviewBody("activity", service, "Synthetic call log", EventId: $"M25-DP-{day}"));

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

        // Three days are submitted and received, and a supervisor confirms each remittance.
        async Task<(RevenueView Line, string Remittance)> Paid(int day, decimal? allowedExtra = null)
        {
            var line = (await revenue.CalculateDayAsync(billing, billed, service, new DateOnly(2026, 10, day), NewId())).Line;
            foreach (var check in new[] { "credentials", "order", "signatures", "notes" })
                await Decide(line.Revision, new BillingReviewBody("release_check", service, "Synthetic file", LineId: line.LineId,
                    Check: check, Result: "passed"));
            var eligibility = Evidence(await Decide(line.Revision, new BillingReviewBody("eligibility", service,
                "Synthetic claim file", LineId: line.LineId, DuplicateClear: true, TimingClear: true)));
            line = await Step(await Step(line, "validate", eligibility), "release", eligibility);
            var approval = Evidence(await Decide(line.Revision, new BillingReviewBody("submission", service,
                "Synthetic claim file", LineId: line.LineId, ExternalId: $"M25-DP-CLAIM-{day}")));
            line = await Step(line, "submit", eligibility, approval);
            line = await Deliver(await Deliver(line, "send", $"M25-DP-DELIVERY-{day}"), "received", $"M25-DP-DELIVERY-{day}",
                $"Synthetic receipt {day}");
            var payment = new BillingReviewBody("payment", service, $"Synthetic remittance advice {day}", LineId: line.LineId,
                ExternalId: $"M25-DP-REMITTANCE-{day}", Amount: line.Amount,
                Allowed: allowedExtra is null ? null : line.Amount + allowedExtra);
            await Reject<ArgumentException>(() => Decide(line.Revision, payment with { Allowed = line.Amount - 0.01m }));
            return (line, Evidence(await Decide(line.Revision, payment)));
        }
        var (first, firstPaid) = await Paid(21, 5m);
        var (second, secondPaid) = await Paid(22);
        var (third, thirdPaid) = await Paid(23);
        var remitted = first.Amount!.Value + second.Amount!.Value;

        // Only a biller reads and records deposits, with a protected request.
        Check((await host.SendAsync("", DepositPath, null)).Status == HttpStatusCode.Unauthorized,
            "Deposits were read without sign-in.");
        foreach (var actor in new[] { coordinator, reviewer, manager })
            await host.ExpectAsync(HttpStatusCode.Forbidden, actor, DepositPath, null, actor + " read the deposits");
        var list = await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, null, "The biller could not read deposits");
        Check(new[] { firstPaid, secondPaid, thirdPaid }.All(id => list.GetProperty("remittances").EnumerateArray()
                .Any(r => r.GetProperty("evidenceId").GetString() == id && r.GetProperty("route").GetString() == "medicaid")),
            $"The confirmed remittances are not offered: {list.GetProperty("remittances")}");

        object Deposit(string id, decimal amount, string route = "medicaid", string reference = "SYN-BANK-1",
            string on = "2026-11-20") =>
            new { kind = "deposit", id, depositedOn = on, amount, route, bankReference = reference };
        var deposit = NewId();
        // The deposit is $5 below its remittances.
        var valid = Deposit(deposit, remitted - 5m);
        foreach (var actor in new[] { coordinator, reviewer })
            await host.ExpectAsync(HttpStatusCode.Forbidden, actor, DepositPath, valid, actor + " recorded a deposit");
        Check((await host.SendAsync(biller, DepositPath, valid, protect: false)).Status == HttpStatusCode.Forbidden,
            "An unprotected deposit was accepted.");
        foreach (var invalid in new[]
        {
            Deposit("not-an-id", 10m), Deposit(NewId(), 0m), Deposit(NewId(), 10.001m), Deposit(NewId(), 10m, route: "bank"),
            Deposit(NewId(), 10m, reference: " "), Deposit(NewId(), 10m, on: "2099-01-01"),
            new { kind = "deposit", id = NewId(), depositedOn = "2026-11-20", amount = "10", route = "medicaid", bankReference = "x" },
            new { kind = "refund", id = NewId() },
            (object)new { kind = "deposit", id = NewId(), depositedOn = "2026-11-20", amount = 10, route = "medicaid",
                bankReference = "x", payroll = true }
        })
            await host.ExpectAsync(HttpStatusCode.BadRequest, biller, DepositPath, invalid, "An invalid deposit was accepted");
        var view = await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, valid, "The deposit was not recorded");
        await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, valid, "A repeated deposit failed");
        await host.ConflictAsync("deposit_reused", biller, DepositPath, Deposit(deposit, remitted));
        await host.ConflictAsync("deposit_reference_used", biller, DepositPath, Deposit(NewId(), remitted));
        Check(view.GetProperty("status").GetString() == "unmatched", $"An empty deposit is not unmatched: {view}");

        // A match names confirmed remittances of the biller's cases, each at most once.
        object Match(string id, string into, params string[] evidence) =>
            new { kind = "match", id, depositId = into, evidenceIds = evidence };
        foreach (var invalid in new[]
        {
            Match(NewId(), deposit), Match(NewId(), deposit, firstPaid, firstPaid), Match(NewId(), NewId(), firstPaid),
            Match("not-an-id", deposit, firstPaid)
        })
            await host.ExpectAsync(HttpStatusCode.BadRequest, biller, DepositPath, invalid, "An invalid match was accepted");
        await host.ExpectAsync(HttpStatusCode.Forbidden, biller, DepositPath, Match(NewId(), deposit, "UNKNOWN-REMITTANCE"),
            "An unknown remittance was matched");
        var matching = NewId();
        view = await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, Match(matching, deposit, firstPaid, secondPaid),
            "The remittances were not matched");
        await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, Match(matching, deposit, secondPaid, firstPaid),
            "A repeated match failed");
        await host.ConflictAsync("deposit_match_reused", biller, DepositPath, Match(matching, deposit, firstPaid));
        Check(view.GetProperty("status").GetString() == "unmatched" &&
            view.GetProperty("difference").GetDecimal() == -5m && view.GetProperty("remitted").GetDecimal() == remitted &&
            view.GetProperty("matches").GetArrayLength() == 2,
            $"A deposit $5 below its remittances is not open as unmatched: {view}");

        // A remittance belongs to one deposit, on its own route.
        var escrow = NewId();
        await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath,
            Deposit(escrow, third.Amount!.Value, "municipal_escrow", "SYN-BANK-2"), "The escrow deposit was not recorded");
        await host.ConflictAsync("deposit_route_differs", biller, DepositPath, Match(NewId(), escrow, thirdPaid));
        var exact = NewId();
        await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, Deposit(exact, third.Amount!.Value, reference: "SYN-BANK-3"),
            "The exact deposit was not recorded");
        await host.ConflictAsync("deposit_remittance_matched", biller, DepositPath, Match(NewId(), exact, firstPaid));
        view = await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, Match(NewId(), exact, thirdPaid),
            "The exact deposit was not matched");
        Check(view.GetProperty("status").GetString() == "matched" && view.GetProperty("difference").GetDecimal() == 0m,
            $"A deposit equal to its remittances is not matched: {view}");
        await host.ConflictAsync("deposit_matched", biller, DepositPath, Match(NewId(), exact, secondPaid));
        list = await host.ExpectAsync(HttpStatusCode.OK, biller, DepositPath, null, "The biller could not read deposits");
        Check(!list.GetProperty("remittances").EnumerateArray().Any() && list.GetProperty("deposits").GetArrayLength() >= 3,
            $"Matched remittances are still offered: {list}");

        // The line shows what was expected, allowed, paid and outstanding, and the deposit that holds its remittance.
        first = await Step(first, "post_payment", firstPaid);
        var line = await host.ExpectAsync(HttpStatusCode.OK, biller, "/api/workspace/billing/lines/" + first.LineId, null,
            "The biller could not open the line");
        var money = line.GetProperty("money");
        var held = line.GetProperty("deposits").EnumerateArray().Single();
        Check(money.GetProperty("expected").GetDecimal() == first.Amount &&
            money.GetProperty("allowed").GetDecimal() == first.Amount + 5m &&
            money.GetProperty("paid").GetDecimal() == first.Amount && money.GetProperty("outstanding").GetDecimal() == 0m &&
            held.GetProperty("depositId").GetString() == deposit && held.GetProperty("status").GetString() == "unmatched",
            $"The line does not show its money and deposit: {money} {held}");

        // The records keep their history, are closed to the web service and are in the reviewer export.
        Check(await True(admin, """
            SELECT bool_and(c.relrowsecurity AND c.relforcerowsecurity
                AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE'))
                AND has_function_privilege('eisc_runtime','eisc_billing_deposit_record(text,jsonb)','EXECUTE')
                AND has_function_privilege('eisc_runtime','eisc_billing_deposit_list(text)','EXECUTE')
                AND NOT has_function_privilege('eisc_runtime','eisc_billing_deposit_view(text,text)','EXECUTE')
                AND NOT has_function_privilege('public','eisc_billing_remittances(text)','EXECUTE')
            FROM pg_class c WHERE c.oid IN ('billing_deposit'::regclass,'billing_deposit_match'::regclass)
            """), "Unexpected privileges on the deposits.");
        foreach (var change in new[] { "UPDATE billing_deposit SET note='x'", "DELETE FROM billing_deposit_match",
                     "TRUNCATE billing_deposit" })
            await Reject<PostgresException>(() => Execute(admin, change));
        Check(await Count(admin, "SELECT count(*) FROM audit_event WHERE action='billing_deposit' AND target_id IN " +
                $"('{deposit}','{escrow}','{exact}')") == 3 &&
            await Count(admin, "SELECT count(*) FROM audit_event WHERE action='billing_deposit_match' AND target_id IN " +
                $"('{deposit}','{exact}')") == 2,
            "The deposits are not in the audit history.");
        Check(await Count(admin, $"SELECT count(*) FROM eisc_case_export_more('AGY-A','{billed}') " +
                "WHERE section='billing_deposit_match'") == 3,
            "The reviewer export leaves out the deposits.");
        Console.WriteLine("M25_DEPOSITS_PASS");
    }
}
