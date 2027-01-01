using System.Net;
using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string FilingReliefPath = "/api/workspace/billing/filing-relief";

    // Part 2 of M25: a supervisor records four separate release checks, each with its source, and a line is released
    // only when all four passed. The filing limit of a day comes from an approved value. After it, the line is held
    // until the biller records relief, which gives a new limit and keeps the original one.
    private static async Task VerifyM25ReleaseChecksAsync(NpgsqlConnection admin, string password)
    {
        const string manager = "M25-RC-ADMIN", proposer = "M25-RC-SUPERVISOR-A", reviewer = "M25-RC-SUPERVISOR-B",
            coordinator = "M25-RC-COORDINATOR", biller = "M25-RC-BILLER", billed = "M25-RC-CASE", service = "M25-RC-SC";
        static string NewId() => Guid.NewGuid().ToString("N");

        await using var host = await BrowserHost.StartAsync(password,
            [(manager, "admin"), (proposer, "supervisor"), (reviewer, "supervisor"), (coordinator, "coordinator"),
                (biller, "biller")],
            () => Execute(admin, $"""
                SELECT set_config('eisc.agency_id','AGY-A',true);
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                VALUES('AGY-A','M25-RC-CHILD','child',true,'Release Example','2025-03-01','TEST',now());
                INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{billed}','child_id','M25-RC-CHILD',
                    'ei_number','M25-200','assigned_coordinator_id','{coordinator}'))).* FROM "case" c WHERE c.id='DEMO-001';
                INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','M25-RC-PLAN','case_id','{billed}'))).*
                    FROM plan p WHERE p.id='IFSP-001';
                INSERT INTO service SELECT (jsonb_populate_record(v,jsonb_build_object('id','{service}','case_id','{billed}',
                    'plan_id','M25-RC-PLAN','authorization_id',NULL,'authorization_version',NULL))).* FROM service v WHERE v.id='SVC-SC-001';
                INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('id','M25-RC-AUTH',
                    'service_id','{service}','start_date','2026-09-01'))).* FROM "authorization" z WHERE z.id='AUTH-SC-001';
                UPDATE service SET authorization_id='M25-RC-AUTH',authorization_version=1 WHERE id='{service}';
                INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                VALUES('AGY-A','25250000000000000000000000000002','{billed}','insurance','25250000000000000000000000000002','new',
                    '2026-09-01',jsonb_build_object('coverage','medicaid'),'Synthetic test','{coordinator}',now());
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','M25-RC-BILLER-CASE','{billed}','{biller}','biller','billing',now()-interval '1 day',
                        '{manager}','TEST',now()-interval '1 day'),
                    ('AGY-A','M25-RC-REVIEW-CASE','{billed}','{reviewer}','supervisor','billing_review',now()-interval '1 day',
                        '{manager}','TEST',now()-interval '1 day');
                INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                    source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
                SELECT agency_id,x.id,'{billed}',kind,'{coordinator}',channel,x.s,x.s+interval '9 minutes',
                    confirmed_facts,source_blob_id,x.s,clock_timestamp(),created_by,clock_timestamp()
                FROM event CROSS JOIN (VALUES ('M25-RC-SEP',timestamptz '2026-09-14T15:02:00Z'),
                    ('M25-RC-OCT',timestamptz '2026-10-26T15:02:00Z')) x(id,s) WHERE event.id='E01';
                """));

        // The coordinator may bill from September.
        await host.ExpectAsync(HttpStatusCode.OK, manager, BillingAuthorityPath, new
        {
            id = NewId(), kind = "rendering", accountId = coordinator, startsOn = "2026-09-01",
            reference = "Synthetic enrollment", basis = "invented"
        }, "The coordinator was not enrolled");

        // An invented filing limit for September service days, proposed and approved by two supervisors.
        var filing = NewId();
        await host.ExpectAsync(HttpStatusCode.BadRequest, proposer, PolicyPath + "/proposals", new
        {
            id = NewId(), ruleId = "M25-FILING-BAD", activity = "claim_filing_limit", source = "Synthetic payer manual",
            section = "Timely filing", effectiveFrom = "2026-09-01", effectiveTo = "2026-09-30", basis = "invented",
            value = new { calendar_days = 90 }
        }, "A filing limit without relief days was proposed");
        await host.ExpectAsync(HttpStatusCode.OK, proposer, PolicyPath + "/proposals", new
        {
            id = filing, ruleId = "M25-FILING", activity = "claim_filing_limit", source = "Synthetic payer manual",
            section = "Timely filing", effectiveFrom = "2026-09-01", effectiveTo = "2026-09-30", basis = "invented",
            value = new { calendar_days = 90, relief_days = 30 }
        }, "The filing limit was not proposed");
        await host.ExpectAsync(HttpStatusCode.OK, reviewer, $"{PolicyPath}/proposals/{filing}/decision",
            new { decision = "approved", reason = "Checked against the synthetic manual" }, "The filing limit was not approved");

        // The supervisor confirms both calls, and the biller calculates both days.
        var revenue = new ScopedRevenueRepository(Connection("eisc_m2_probe", password), Agency);
        var supervising = new RepositoryIdentity(Agency, reviewer, "audit");
        var billing = new RepositoryIdentity(Agency, biller, "billing");
        async Task<JsonElement> Decide(int revision, BillingReviewBody body) =>
            JsonSerializer.SerializeToElement(await revenue.DecideBillingReviewAsync(supervising,
                new BillingReviewCommand(billed, NewId(), revision, body)));
        foreach (var call in new[] { "M25-RC-SEP", "M25-RC-OCT" })
            await Decide(0, new BillingReviewBody("activity", service, "Synthetic call log", EventId: call));
        var september = (await revenue.CalculateDayAsync(billing, billed, service, new DateOnly(2026, 9, 14), NewId())).Line;
        var october = (await revenue.CalculateDayAsync(billing, billed, service, new DateOnly(2026, 10, 26), NewId())).Line;
        Check(september.Units > 0 && october.Units > 0, "The confirmed days were not calculated.");
        async Task<RevenueView> Validate(RevenueView line, string? evidence) => (await revenue.ExecuteStableAsync(billing,
            new(billed, service, line.LineId, "validate", line.Revision, NewId(), EvidenceId: evidence))).Line;

        // Without checks, the line names each missing one, and the passed filing limit.
        var held = await Validate(september, null);
        Check(new[] { "credentials_check_required", "order_check_required", "signatures_check_required",
                "notes_check_required", "filing_limit_passed" }.All(held.HoldReasons.Contains) &&
            !held.HoldReasons.Contains("credential_gap"),
            $"The line does not name each missing check: {string.Join(",", held.HoldReasons)}");

        // Each check is its own record with its source. A failure needs its reason.
        var eligibility = (await Decide(held.Revision, new BillingReviewBody("eligibility", service, "Synthetic claim file",
            LineId: held.LineId, DuplicateClear: true, TimingClear: true))).GetProperty("evidence")[0].GetProperty("id").GetString();
        BillingReviewBody Checked(string check, string result, string? note = null) =>
            new("release_check", service, $"Synthetic {check} file", note, LineId: held.LineId, Check: check, Result: result);
        foreach (var invalid in new[] { Checked("notes", "failed"), Checked("payroll", "passed"), Checked("notes", "maybe") })
            await Reject<ArgumentException>(() => Decide(held.Revision, invalid));
        foreach (var check in new[] { "credentials", "order", "signatures" })
            await Decide(held.Revision, Checked(check, "passed"));
        await Decide(held.Revision, Checked("notes", "failed", "Synthetic: the note lacks the outcome of the call"));
        held = await Validate(held, eligibility);
        Check(held.State == "Held" && held.HoldReasons.Order().SequenceEqual(["filing_limit_passed", "notes_check_failed"]),
            $"The failed check or the filing limit does not hold the line: {string.Join(",", held.HoldReasons)}");

        var detail = await host.ExpectAsync(HttpStatusCode.OK, biller, "/api/workspace/billing/lines/" + held.LineId, null,
            "The biller could not open the line");
        var clock = detail.GetProperty("filing");
        var today = DateOnly.Parse(clock.GetProperty("today").GetString()!);
        Check(detail.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("result").GetString())
                .SequenceEqual(["passed", "passed", "passed", "failed"]) &&
            clock.GetProperty("dayLimit").GetString() == "2026-12-13" &&
            clock.GetProperty("holds").EnumerateArray().Single().GetString() == "filing_limit_passed",
            $"The line does not show its checks and filing limit: {detail.GetProperty("checks")} {clock}");

        // The newest check counts.
        await Decide(held.Revision, Checked("notes", "passed"));

        // Only the biller of the case records relief, with a protected request and dates in order.
        object Relief(string id, string lineId, string notice, string acknowledged, string documentation = "Synthetic reason",
            string acknowledgment = "Synthetic acknowledgment") =>
            new { id, lineId, documentation, noticeSentOn = notice, acknowledgedOn = acknowledged, acknowledgment };
        var relief = NewId();
        var valid = Relief(relief, held.LineId, "2026-12-20", today.ToString("yyyy-MM-dd"));
        Check((await host.SendAsync("", FilingReliefPath, valid)).Status == HttpStatusCode.Unauthorized,
            "Relief was recorded without sign-in.");
        foreach (var actor in new[] { coordinator, reviewer, manager })
            await host.ExpectAsync(HttpStatusCode.Forbidden, actor, FilingReliefPath, valid, actor + " recorded relief");
        Check((await host.SendAsync(biller, FilingReliefPath, valid, protect: false)).Status == HttpStatusCode.Forbidden,
            "An unprotected relief was accepted.");
        foreach (var invalid in new[]
        {
            Relief("not-an-id", held.LineId, "2026-12-20", "2026-12-21"),
            Relief(NewId(), held.LineId, "2026-12-21", "2026-12-20"),
            Relief(NewId(), held.LineId, "2026-12-20", today.AddDays(1).ToString("yyyy-MM-dd")),
            Relief(NewId(), held.LineId, "2026-09-13", "2026-12-21"),
            Relief(NewId(), held.LineId, "2026-12-20", "2026-12-21", documentation: " "),
            Relief(NewId(), held.LineId, "2026-12-20", "2026-12-21", acknowledgment: ""),
            (object)new { id = NewId(), lineId = held.LineId, documentation = "x", noticeSentOn = "2026-12-20",
                acknowledgedOn = "2026-12-21", acknowledgment = "x", amount = 1 }
        })
            await host.ExpectAsync(HttpStatusCode.BadRequest, biller, FilingReliefPath, invalid, "Invalid relief was accepted");
        await host.ConflictAsync("filing_limit_unknown", biller, FilingReliefPath,
            Relief(NewId(), october.LineId, "2026-12-20", "2026-12-21"));

        // Relief gives a new limit after the acknowledgment. The original limit stays, and a repeat is stored once.
        clock = await host.ExpectAsync(HttpStatusCode.OK, biller, FilingReliefPath, valid, "Relief was not recorded");
        await host.ExpectAsync(HttpStatusCode.OK, biller, FilingReliefPath, valid, "A repeated relief failed");
        await host.ConflictAsync("filing_relief_reused", biller, FilingReliefPath,
            Relief(relief, held.LineId, "2026-12-19", today.ToString("yyyy-MM-dd")));
        await host.ConflictAsync("filing_relief_recorded", biller, FilingReliefPath,
            Relief(NewId(), held.LineId, "2026-12-19", today.ToString("yyyy-MM-dd")));
        Check(clock.GetProperty("dayLimit").GetString() == "2026-12-13" &&
            clock.GetProperty("limit").GetString() == today.AddDays(30).ToString("yyyy-MM-dd") &&
            clock.GetProperty("holds").GetArrayLength() == 0 &&
            clock.GetProperty("relief").GetProperty("acknowledgment").GetString() == "Synthetic acknowledgment",
            $"Relief did not give the new limit: {clock}");

        var validated = await Validate(held, eligibility);
        Check(validated.State == "Validated" && validated.HoldReasons.Length == 0,
            $"The checked line with relief was not validated: {string.Join(",", validated.HoldReasons)}");

        // A service on October 26 has January 24 as day 90, and relief does not change it.
        await using (var tx = await admin.BeginTransactionAsync())
        {
            await Execute(admin, $"""
                SELECT set_config('eisc.agency_id','AGY-A',true);
                INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,
                    rule_json,version,created_by,created_at)
                VALUES('AGY-A','M25-FILING-OCT','NYC','claim_filing_limit','Synthetic payer manual','Timely filing',
                    '2026-10-26','2026-10-26',jsonb_build_object('calendar_days',90,'relief_days',30),1,'{reviewer}',now());
                INSERT INTO billing_filing_relief(agency_id,id,case_id,line_id,documentation,notice_sent_on,acknowledged_on,
                    acknowledgment,recorded_by,created_at)
                VALUES('AGY-A','{NewId()}','{billed}','{october.LineId}','Synthetic reason','2026-10-30','2026-11-02',
                    'Synthetic acknowledgment','{biller}',now());
                """);
            var october90 = JsonSerializer.Deserialize<JsonElement>((string)(await Scalar(admin,
                "SELECT eisc_billing_filing_clock('AGY-A',@line)::text", ("line", october.LineId)))!);
            Check(october90.GetProperty("dayLimit").GetString() == "2027-01-24" &&
                october90.GetProperty("limit").GetString() == "2027-01-24",
                $"October 26 does not have January 24 as day 90: {october90}");
            await tx.RollbackAsync();
        }

        // The records keep their history, are closed to the web service and are in the reviewer export.
        Check(await True(admin, """
            SELECT c.relrowsecurity AND c.relforcerowsecurity
                AND NOT has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                AND NOT has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                AND has_function_privilege('eisc_runtime','eisc_billing_filing_relief_record(text,jsonb)','EXECUTE')
                AND NOT has_function_privilege('eisc_runtime','eisc_billing_filing_clock(text,text)','EXECUTE')
                AND NOT has_function_privilege('public','eisc_billing_line_filing(text)','EXECUTE')
            FROM pg_class c WHERE c.oid='billing_filing_relief'::regclass
            """), "Unexpected privileges on the filing relief.");
        foreach (var change in new[] { "UPDATE billing_filing_relief SET note='x'", "DELETE FROM billing_filing_relief",
                     "TRUNCATE billing_filing_relief" })
            await Reject<PostgresException>(() => Execute(admin, change));
        Check(await Count(admin, $"SELECT count(*) FROM audit_event WHERE action='billing_filing_relief' AND target_id='{held.LineId}'") == 1 &&
            await Count(admin, $"SELECT count(*) FROM audit_event WHERE action='billing_evidence_release_check' AND target_id='{held.LineId}'") == 5,
            "The relief and the checks are not in the audit history.");
        Check(await Count(admin, $"SELECT count(*) FROM eisc_case_export_more('AGY-A','{billed}') " +
                "WHERE section='billing_filing_relief'") == 1,
            "The reviewer export leaves out the relief.");
        Console.WriteLine("M25_RELEASE_CHECKS_PASS");
    }
}
