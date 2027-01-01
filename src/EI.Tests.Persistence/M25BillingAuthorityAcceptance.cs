using System.Net;
using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string BillingAuthorityPath = "/api/workspace/billing-authority";

    // Part 1 of M25: an administrator records who may bill. A line whose day has no current entity, agreement,
    // enrollment for its payer route, or enrollment of the person who did the work is held, and the hold says what
    // is missing. The route comes from the child's insurance on the day of service.
    private static async Task VerifyM25BillingAuthorityAsync(NpgsqlConnection admin, string password)
    {
        const string manager = "M25-ADMIN", supervisor = "M25-SUPERVISOR", coordinator = "M25-COORDINATOR",
            biller = "M25-BILLER", billed = "M25-CASE";
        static string NewId() => Guid.NewGuid().ToString("N");

        await using var host = await BrowserHost.StartAsync(password,
            [(manager, "admin"), (supervisor, "supervisor"), (coordinator, "coordinator"), (biller, "biller")],
            () => Execute(admin, $"""
                SELECT set_config('eisc.agency_id','AGY-A',true);
                -- A case of its own, so that no other case of the child holds its days.
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                VALUES('AGY-A','M25-CHILD','child',true,'Billing Example','2025-02-01','TEST',now());
                INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{billed}','child_id','M25-CHILD',
                    'ei_number','M25-100','assigned_coordinator_id','{coordinator}'))).* FROM "case" c WHERE c.id='DEMO-001';
                INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','M25-PLAN','case_id','{billed}'))).*
                    FROM plan p WHERE p.id='IFSP-001';
                INSERT INTO service SELECT (jsonb_populate_record(v,jsonb_build_object('id','M25-SC','case_id','{billed}',
                    'plan_id','M25-PLAN','authorization_id',NULL,'authorization_version',NULL))).* FROM service v WHERE v.id='SVC-SC-001';
                INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('id','M25-AUTH','service_id','M25-SC'))).*
                    FROM "authorization" z WHERE z.id='AUTH-SC-001';
                UPDATE service SET authorization_id='M25-AUTH',authorization_version=1 WHERE id='M25-SC';
                INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
                VALUES('AGY-A','25250000000000000000000000000001','{billed}','insurance','25250000000000000000000000000001','new',
                    '2026-09-01',jsonb_build_object('coverage','medicaid'),'Synthetic test','{coordinator}',now());
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','M25-BILLER-CASE','{billed}','{biller}','biller','billing',now()-interval '1 day',
                    '{manager}','TEST',now()-interval '1 day');
                """));
        Task<JsonElement> Expect(HttpStatusCode expected, string actor, object? body, string message) =>
            host.ExpectAsync(expected, actor, BillingAuthorityPath, body, message);
        Task Conflict(string code, object body) => host.ConflictAsync(code, manager, BillingAuthorityPath, body);
        object Record(string id, string kind, string? startsOn = "2027-06-01", string? endsOn = null, string? name = null,
            string? providerNumber = null, string? route = null, string? accountId = null, string? endsId = null,
            string reference = "Synthetic reference", string basis = "invented") =>
            new { id, kind, name, providerNumber, route, accountId, endsId, startsOn, endsOn, reference, basis };

        // Only administrators record it, supervisors may read it, and a save must be protected.
        Check((await host.SendAsync("", BillingAuthorityPath)).Status == HttpStatusCode.Unauthorized,
            "Who may bill is public.");
        await Expect(HttpStatusCode.Forbidden, coordinator, null, "A coordinator read who may bill");
        await Expect(HttpStatusCode.Forbidden, biller, null, "A biller read who may bill");
        var seeded = await Expect(HttpStatusCode.OK, supervisor, null, "A supervisor could not read who may bill");
        var known = seeded.GetProperty("records").GetArrayLength();
        Check(known >= 5 &&
            seeded.GetProperty("records").EnumerateArray().All(r => r.GetProperty("basis").GetString() == "invented"),
            $"The invented records are not shown as such: {seeded}");
        await Expect(HttpStatusCode.Forbidden, supervisor, Record(NewId(), "agreement"), "A supervisor recorded");
        await Expect(HttpStatusCode.Forbidden, coordinator, Record(NewId(), "agreement"), "A coordinator recorded");
        Check((await host.SendAsync(manager, BillingAuthorityPath, Record(NewId(), "agreement"), protect: false)).Status
            == HttpStatusCode.Forbidden, "An unprotected save was accepted.");

        foreach (var invalid in new[]
        {
            Record("not-an-id", "agreement"), Record(NewId(), "licence"), Record(NewId(), "agreement", startsOn: null),
            Record(NewId(), "entity", name: "Synthetic Entity"), Record(NewId(), "enrollment", route: "commercial"),
            Record(NewId(), "agreement", route: "medicaid"), Record(NewId(), "rendering", accountId: biller),
            Record(NewId(), "agreement", "2027-06-01", "2027-05-01"), Record(NewId(), "agreement", reference: ""),
            Record(NewId(), "agreement", basis: "guessed"), Record(NewId(), "end", startsOn: null, endsOn: "2027-01-01"),
            (object)new { id = NewId(), kind = "agreement", startsOn = "2027-06-01", reference = "x", basis = "invented", units = 2 }
        })
            await Expect(HttpStatusCode.BadRequest, manager, invalid, "An invalid record was accepted");

        // A repeated save is stored once, and the same ID with other content is refused.
        var agreement = NewId();
        var view = await Expect(HttpStatusCode.OK, manager, Record(agreement, "agreement"), "Not recorded");
        await Expect(HttpStatusCode.OK, manager, Record(agreement, "agreement"), "A repeated save failed");
        await Conflict("billing_authority_reused", Record(agreement, "agreement", reference: "Another reference"));
        Check(await Count(admin, $"SELECT count(*) FROM billing_authority WHERE id='{agreement}'") == 1 &&
            view.GetProperty("records").GetArrayLength() == known + 1, "The agreement was not stored once.");

        // One billing entity at a time.
        await Conflict("billing_entity_overlaps",
            Record(NewId(), "entity", "2027-06-01", name: "Second Entity (fictional)", providerNumber: "SYN-0002"));

        // An end closes an earlier record once, and inside its period.
        await Conflict("billing_authority_end_outside", Record(NewId(), "end", null, "2027-05-31", endsId: agreement));
        var enrolled = NewId();
        await Expect(HttpStatusCode.OK, manager, Record(enrolled, "rendering", "2026-10-01", accountId: coordinator),
            "The coordinator was not enrolled");
        await Expect(HttpStatusCode.OK, manager, Record(NewId(), "end", null, "2026-12-06", endsId: enrolled),
            "The coordinator's enrollment was not ended");
        await Conflict("billing_authority_ended", Record(NewId(), "end", null, "2026-11-30", endsId: enrolled));

        // The coordinator's call on the day after their enrollment ended.
        await Execute(admin, $"""
            SELECT set_config('eisc.agency_id','AGY-A',true);
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
            SELECT agency_id,'M25-CALL','{billed}',kind,'{coordinator}',channel,'2026-12-07T15:02:00Z','2026-12-07T15:11:00Z',
                confirmed_facts,source_blob_id,'2026-12-07T15:02:00Z',clock_timestamp(),created_by,clock_timestamp()
            FROM event WHERE id='E01';
            """);

        // The route comes from the child's insurance, and the people from the counted work.
        await Execute(admin, "SELECT set_config('eisc.agency_id','AGY-A',false)");
        try
        {
            async Task<JsonElement> Authority(string day, params string[] events) =>
                JsonSerializer.Deserialize<JsonElement>((string)(await Scalar(admin,
                    "SELECT eisc_billing_line_authority(@case,@day,@events)::text",
                    ("case", events.Contains("M25-CALL") || events.Length == 0 ? billed : "DEMO-001"),
                    ("day", DateOnly.Parse(day)), ("events", events)))!);
            static string[] Holds(JsonElement authority) =>
                authority.GetProperty("holds").EnumerateArray().Select(h => h.GetString()!).ToArray();

            var covered = await Authority("2026-10-26", "E01", "E02");
            Check(covered.GetProperty("route").GetString() == "medicaid" &&
                covered.GetProperty("entity").GetProperty("providerNumber").GetString() == "SYN-0001" &&
                Holds(covered).Length == 0 && covered.GetProperty("people").EnumerateArray().Single()
                    .GetProperty("enrolled").GetBoolean(),
                $"The seeded day is not covered: {covered}");
            var ended = await Authority("2026-12-07", "M25-CALL");
            Check(Holds(ended).SequenceEqual(["rendering_enrollment_required"]) &&
                !ended.GetProperty("people")[0].GetProperty("enrolled").GetBoolean(),
                $"The ended enrollment still counts: {ended}");
            Check(Holds(await Authority("2026-12-06", "M25-CALL")).Length == 0, "The last day of an enrollment was held.");
            Check(Holds(await Authority("2026-12-07")).SequenceEqual(["rendering_enrollment_required"]),
                "A day without counted work names nobody who may bill.");
            Check(Holds(await Authority("2026-08-31", "E01")).SequenceEqual(["payer_route_unknown"]),
                "A day without recorded insurance has a route.");
            Check(Holds(await Authority("2025-12-31", "E01")).SequenceEqual(["billing_entity_required",
                "billing_agreement_required", "payer_route_unknown", "rendering_enrollment_required"]),
                "A day before every record was not held for each of them.");
        }
        finally
        {
            await Execute(admin, "SELECT set_config('eisc.agency_id','',false)");
        }

        // A line for that call is held, and the hold says what is missing.
        var queue = await host.ExpectAsync(HttpStatusCode.OK, biller, "/api/workspace/billing/lines", null,
            "The biller could not open the queue");
        var candidate = queue.GetProperty("candidates").EnumerateArray()
            .Where(c => c.GetProperty("day").GetString() == "2026-12-07").ToArray();
        Check(candidate.Length == 1 && candidate[0].GetProperty("holds").GetArrayLength() == 0,
            $"The day of the call cannot be calculated: {queue.GetProperty("candidates")}");
        var repository = new ScopedRevenueRepository(Connection("eisc_m2_probe", password), Agency);
        var billing = new RepositoryIdentity(Agency, biller, "billing");
        var day = await repository.CalculateDayAsync(billing, billed, "M25-SC", new DateOnly(2026, 12, 7),
            NewId());
        async Task<RevenueView> Validate(int revision) => (await repository.ExecuteStableAsync(billing,
            new(billed, "M25-SC", day.Line.LineId, "validate", revision, NewId()))).Line;
        var held = await Validate(day.Line.Revision);
        Check(held.State == "Held" && held.HoldReasons.Contains("rendering_enrollment_required") &&
            !held.HoldReasons.Any(h => h is "billing_entity_required" or "billing_agreement_required"
                or "billing_enrollment_required" or "payer_route_unknown"),
            $"The line was not held for the missing enrollment: {string.Join(",", held.HoldReasons)}");
        var line = await host.ExpectAsync(HttpStatusCode.OK, biller, "/api/workspace/billing/lines/" + day.Line.LineId,
            null, "The biller could not open the line");
        var authority = line.GetProperty("authority");
        Check(authority.GetProperty("route").GetString() == "medicaid" &&
            authority.GetProperty("people").EnumerateArray().Single().GetProperty("accountId").GetString() == coordinator,
            $"The line does not show who did the work: {authority}");

        await Expect(HttpStatusCode.OK, manager, Record(NewId(), "rendering", "2026-12-07", accountId: coordinator),
            "The coordinator was not enrolled again");
        var lifted = await Validate(held.Revision);
        Check(!lifted.HoldReasons.Contains("rendering_enrollment_required"),
            $"The enrollment did not lift the hold: {string.Join(",", lifted.HoldReasons)}");

        // Every record is in the audit history and in the reviewer export of the case.
        Check(await Count(admin, "SELECT count(*) FROM audit_event WHERE action LIKE 'billing_authority_%' " +
                "AND target_kind='billing_authority'") == 4,
            "The records are not in the audit history.");
        Check(await Count(admin, $"SELECT count(*) FROM eisc_case_export_more('AGY-A','{billed}') " +
                "WHERE section='billing_authority'") >= 6,
            "The reviewer export leaves out who may bill.");
        Console.WriteLine("M25_BILLING_AUTHORITY_PASS");
    }
}
