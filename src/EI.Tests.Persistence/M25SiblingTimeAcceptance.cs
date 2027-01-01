using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Part 5 of M25: one call about two siblings. A supervisor splits its minutes between the children, each child's
    // line counts only its own share, and the call is never counted twice.
    private static async Task VerifyM25SiblingTimeAsync(NpgsqlConnection admin, string password)
    {
        const string manager = "M25-SB-ADMIN", reviewer = "M25-SB-SUPERVISOR", partial = "M25-SB-SUPERVISOR-2",
            coordinator = "M25-SB-COORDINATOR", biller = "M25-SB-BILLER";
        string[] cases = ["M25-SB-CASE-A", "M25-SB-CASE-B"];
        static string NewId() => Guid.NewGuid().ToString("N");

        var setup = string.Join("\n", cases.Select((c, i) => $"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
            VALUES('AGY-A','{c}-CHILD','child',true,'Sibling {i + 1} Example','2025-05-01','TEST',now());
            INSERT INTO "case" SELECT (jsonb_populate_record(x,jsonb_build_object('id','{c}','child_id','{c}-CHILD',
                'ei_number','M25-50{i}','assigned_coordinator_id','{coordinator}'))).* FROM "case" x WHERE x.id='DEMO-001';
            INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','{c}-PLAN','case_id','{c}'))).*
                FROM plan p WHERE p.id='IFSP-001';
            INSERT INTO service SELECT (jsonb_populate_record(v,jsonb_build_object('id','{c}-SC','case_id','{c}',
                'plan_id','{c}-PLAN','authorization_id',NULL,'authorization_version',NULL))).* FROM service v WHERE v.id='SVC-SC-001';
            INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('id','{c}-AUTH',
                'service_id','{c}-SC','start_date','2026-10-01'))).* FROM "authorization" z WHERE z.id='AUTH-SC-001';
            UPDATE service SET authorization_id='{c}-AUTH',authorization_version=1 WHERE id='{c}-SC';
            INSERT INTO family_record(agency_id,id,case_id,kind,subject,change,valid_from,details,source,recorded_by,created_at)
            VALUES('AGY-A','2525000000000000000000000000001{i}','{c}','insurance','2525000000000000000000000000001{i}','new',
                '2026-10-01',jsonb_build_object('coverage','medicaid'),'Synthetic test','{coordinator}',now());
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES('AGY-A','{c}-BILLER','{c}','{biller}','biller','billing',now()-interval '1 day','{manager}','TEST',
                    now()-interval '1 day'),
                ('AGY-A','{c}-REVIEW','{c}','{reviewer}','supervisor','billing_review',now()-interval '1 day','{manager}',
                    'TEST',now()-interval '1 day');
            -- One call about both children on October 21, and one on October 22, recorded in each child's case.
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
            SELECT agency_id,'{c}-'||d,'{c}',kind,'{coordinator}',channel,x.s,x.s+interval '20 minutes',
                confirmed_facts,source_blob_id,x.s,clock_timestamp(),created_by,clock_timestamp()
            FROM event CROSS JOIN (VALUES (21),(22)) v(d)
            CROSS JOIN LATERAL (SELECT timestamptz '2026-10-01T15:02:00Z'+(v.d-1)*interval '1 day' AS s) x WHERE event.id='E01';
            """)) + $"""

            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES('AGY-A','M25-SB-PARTIAL','{cases[0]}','{partial}','supervisor','billing_review',now()-interval '1 day',
                '{manager}','TEST',now()-interval '1 day');
            """;
        await using var host = await BrowserHost.StartAsync(password,
            [(manager, "admin"), (reviewer, "supervisor"), (partial, "supervisor"), (coordinator, "coordinator"),
                (biller, "biller")],
            () => Execute(admin, "SELECT set_config('eisc.agency_id','AGY-A',true);\n" + setup));
        await host.ExpectAsync(System.Net.HttpStatusCode.OK, manager, BillingAuthorityPath, new
        {
            id = NewId(), kind = "rendering", accountId = coordinator, startsOn = "2026-10-01",
            reference = "Synthetic enrollment", basis = "invented"
        }, "The coordinator was not enrolled");

        var revenue = new ScopedRevenueRepository(Connection("eisc_m2_probe", password), Agency);
        var supervising = new RepositoryIdentity(Agency, reviewer, "audit");
        var billing = new RepositoryIdentity(Agency, biller, "billing");
        BillingReviewCommand Split(string request, int day, params int[] minutes) =>
            new(cases[0], request, 0, new BillingReviewBody("split", $"{cases[0]}-SC", "Synthetic call log about both children",
                EventId: $"{cases[0]}-{day}",
                Shares: minutes.Select((m, i) => new BillingShare(cases[i], $"{cases[i]}-{day}", m)).ToArray()));
        Task<object> Decide(RepositoryIdentity who, BillingReviewCommand command) =>
            revenue.DecideBillingReviewAsync(who, command);
        async Task<RevenueView> Calculate(int child, int day) =>
            (await revenue.CalculateDayAsync(billing, cases[child], $"{cases[child]}-SC", new DateOnly(2026, 10, day),
                NewId())).Line;

        // The review shows the same call in the sibling's case.
        var review = JsonSerializer.SerializeToElement(await revenue.ReadBillingReviewAsync(supervising, cases[0]));
        var activity = review.GetProperty("activities").EnumerateArray()
            .Single(a => a.GetProperty("eventId").GetString() == $"{cases[0]}-21");
        Check(activity.GetProperty("sharedWith").EnumerateArray().Single().GetProperty("caseId").GetString() == cases[1],
            $"The sibling's copy of the call is not shown: {activity}");

        // The split needs every child's share, adding up to the call's minutes, from a supervisor of both cases.
        foreach (var invalid in new[]
        {
            Split(NewId(), 21, 10, 11), Split(NewId(), 21, 10, 9), Split(NewId(), 21, 20, 0),
            Split(NewId(), 21, 20),
            Split(NewId(), 21, 10, 10) with { ExpectedRevision = 1 },
            new BillingReviewCommand(cases[0], NewId(), 0, new BillingReviewBody("split", $"{cases[0]}-SC", "Synthetic",
                EventId: $"{cases[0]}-21",
                Shares: [new BillingShare(cases[0], $"{cases[0]}-21", 10), new BillingShare(cases[1], $"{cases[1]}-22", 10)])),
            new BillingReviewCommand(cases[0], NewId(), 0, new BillingReviewBody("split", $"{cases[0]}-SC", "Synthetic",
                EventId: $"{cases[0]}-21",
                Shares: [new BillingShare(cases[0], $"{cases[0]}-21", 10), new BillingShare(cases[0], $"{cases[0]}-21", 10)]))
        })
            await Reject<ArgumentException>(() => Decide(supervising, invalid));
        await Reject<UnauthorizedAccessException>(() => Decide(new RepositoryIdentity(Agency, partial, "audit"),
            Split(NewId(), 21, 10, 10)));
        await Reject<UnauthorizedAccessException>(() => Decide(new RepositoryIdentity(Agency, biller, "audit"),
            Split(NewId(), 21, 10, 10)));
        Check(await Count(admin, "SELECT count(*) FROM revenue_evidence WHERE case_id LIKE 'M25-SB-%'") == 0,
            "A refused split left evidence.");

        // A 20-minute call split evenly gives each child 10 minutes. A repeated save is stored once.
        var even = Split(NewId(), 21, 10, 10);
        var first = JsonSerializer.SerializeToElement(await Decide(supervising, even));
        var again = JsonSerializer.SerializeToElement(await Decide(supervising, even));
        Check(first.GetProperty("groupId").GetString() == again.GetProperty("groupId").GetString() &&
            await Count(admin, "SELECT count(*) FROM revenue_evidence WHERE case_id LIKE 'M25-SB-%'") == 4,
            "The split was not stored once.");
        var lineA = await Calculate(0, 21);
        var lineB = await Calculate(1, 21);
        Check(lineA.State != "Held" && lineB.State != "Held" && lineA.CountedMinutes == 10 && lineB.CountedMinutes == 10 &&
            lineA.ComputedMinutes == 20 && lineA.CountedMinutes + lineB.CountedMinutes == 20,
            $"The even split was not counted once: {lineA} {lineB}");
        Check(!JsonSerializer.Serialize(lineA).Contains(cases[1], StringComparison.Ordinal),
            "The line shows the sibling's case.");

        // The same call cannot be confirmed or split again.
        await Reject<OperationConflictException>(() => Decide(supervising, new BillingReviewCommand(cases[1], NewId(), 0,
            new BillingReviewBody("activity", $"{cases[1]}-SC", "Synthetic call log", EventId: $"{cases[1]}-21"))));
        await Reject<OperationConflictException>(() => Decide(supervising, Split(NewId(), 21, 15, 5)));
        await Reject<InvalidOperationException>(() => Decide(supervising, even with
        {
            Body = even.Body with { Shares = [new BillingShare(cases[0], $"{cases[0]}-21", 15), new BillingShare(cases[1], $"{cases[1]}-21", 5)] }
        }));

        // An uneven split counts each share, still never more than the call.
        await Decide(supervising, Split(NewId(), 22, 14, 6));
        lineA = await Calculate(0, 22);
        lineB = await Calculate(1, 22);
        Check(lineA.CountedMinutes == 14 && lineB.CountedMinutes == 6, $"The uneven split was not counted: {lineA} {lineB}");
        review = JsonSerializer.SerializeToElement(await revenue.ReadBillingReviewAsync(supervising, cases[1]));
        activity = review.GetProperty("activities").EnumerateArray()
            .Single(a => a.GetProperty("eventId").GetString() == $"{cases[1]}-22");
        Check(activity.GetProperty("share").GetProperty("minutes").GetInt32() == 6 &&
            activity.GetProperty("share").GetProperty("of").GetInt32() == 20, $"The review does not show the share: {activity}");

        // The splits keep their history and are audited and exported for each child.
        await Reject<PostgresException>(() => Execute(admin,
            "UPDATE revenue_evidence SET payload='{}' WHERE case_id='M25-SB-CASE-A' AND kind='allocation'"));
        Check(await Count(admin, "SELECT count(*) FROM audit_event WHERE action='billing_evidence_allocation' " +
                "AND target_id LIKE 'M25-SB-CASE-%'") == 4,
            "The splits are not in the audit history.");
        // Billing evidence is a section of each case's reviewer export.
        foreach (var c in cases)
            Check(await Count(admin, "SELECT count(*) FROM revenue_evidence WHERE kind='allocation' " +
                    $"AND case_id='{c}' AND payload ? 'groupId'") == 2,
                $"The case {c} does not hold its own splits.");
        Console.WriteLine("M25_SIBLING_TIME_PASS");
    }
}
