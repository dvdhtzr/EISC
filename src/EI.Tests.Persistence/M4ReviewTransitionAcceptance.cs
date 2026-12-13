using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyReviewTransitionAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await RegisterRevenueBlob(
            admin, store, "M4-SIGNED-CHANGE-BLOB",
            new
            {
                synthetic = true,
                caseId = CaseId,
                serviceId = "SVC-SPCH-001",
                authorizationId = "AUTH-SPCH-001",
                authorizationVersion = 1,
                requestedFrequency = "1x weekly",
                requestedUnits = 20
            });

        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-REVIEW-SCOPE',
                'DEMO-001','OSC-001',
                'coordinator','review',
                clock_timestamp(),'M3-REVIEWER',
                'TEST',clock_timestamp());

            INSERT INTO event (
                agency_id,id,case_id,kind,author_id,
                participant_id,channel,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-SIGNED-CHANGE',
                'DEMO-001','parent_signed_change',
                'M3-REVIEWER','PRN-001','written',
                '[
                    {
                        "id":"service:SVC-SPCH-001",
                        "text":"Speech service",
                        "attributedTo":"parent"
                    },
                    {
                        "id":"authorization:AUTH-SPCH-001:1",
                        "text":"Original authorization",
                        "attributedTo":"parent"
                    },
                    {
                        "id":"requested_frequency",
                        "text":"1x weekly",
                        "attributedTo":"parent"
                    }
                ]'::jsonb,
                'M4-SIGNED-CHANGE-BLOB',
                '2026-10-26T13:00:00Z',
                clock_timestamp(),
                'M3-REVIEWER',clock_timestamp());
            """);

        const string path = "/cases/DEMO-001/workflow/actions";

        var request = new ReviewTransitionBody(
            "record_change_request",
            "SVC-SPCH-001",
            "M4-VERIFIED-CHANGE");

        var route = request with
        {
            Operation = "route_to_eiod"
        };

        var transition = new ReviewTransitionBody(
            "plan_transition", null, null);

        var unverified = await ApiPostAsync(
            coordinator, path, request,
            "M4-UNVERIFIED-CHANGE", "0");

        Check(
            unverified.Status == HttpStatusCode.Conflict,
            "Unverified change request was accepted.");

        await Execute(admin, """
            INSERT INTO case_stage_evidence (
                agency_id,id,case_id,kind,blob_id,
                event_id,service_id,reviewer_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-VERIFIED-CHANGE',
                'DEMO-001','verified_change_request',
                'M4-SIGNED-CHANGE-BLOB',
                'M4-SIGNED-CHANGE','SVC-SPCH-001',
                'M3-REVIEWER','M3-REVIEWER',
                clock_timestamp());
            """);

        var authorizations = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(a) ORDER BY a.id,a.version
            )::text FROM "authorization" a
            """);

        var services = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(s) ORDER BY s.id
            )::text FROM service s
            """);

        var tasks = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(t) ORDER BY t.id
            )::text FROM task t
            """);

        var payments = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        var auditBefore = await Count(admin, """
            SELECT count(*) FROM audit_event
            WHERE action = 'record_review_transition_action'
            """);

        var probes = new[]
        {
            (
                Result: await ApiPostAsync(
                    anonymous, path, request, "M4-PROBE", "0"),
                Expected: 401
            ),
            (
                Result: await ApiPostAsync(
                    biller, path, request, "M4-PROBE", "0"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    "/cases/M3-CASE/workflow/actions",
                    request, "M4-PROBE", "0"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    "/cases/M4-ADMITTED-CASE/workflow/actions",
                    transition, "M4-PROBE", "0"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, request, null, "0"),
                Expected: 400
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, request, "M4-PROBE", null),
                Expected: 428
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, request, "M4-PROBE", "1"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, route, "M4-PROBE", "0"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path,
                    request with { ServiceId = "SVC-SI-001" },
                    "M4-PROBE", "0"),
                Expected: 409
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Result.Status == probe.Expected,
                $"Expected {probe.Expected}; received " +
                $"{(int)probe.Result.Status}: " +
                probe.Result.Body);

        Check(await Count(admin,
            "SELECT count(*) FROM review_transition_action") == 0,
            "Rejected action created state.");

        async Task<JsonElement> Apply(
            ReviewTransitionBody body,
            string key,
            string expected,
            int revision,
            string state)
        {
            var before = await Count(admin,
                "SELECT count(*) FROM review_transition_action");

            var responses = await Task.WhenAll(
                Enumerable.Range(0, 4)
                    .Select(_ => ApiPostAsync(
                        coordinator, path, body, key, expected)));

            Check(
                responses.All(r => r.Status == HttpStatusCode.OK),
                "Workflow action failed: " +
                string.Join(" | ", responses.Select(
                    r => $"{(int)r.Status}:{r.Body}")));

            Check(
                responses.Select(r => r.Body)
                    .Distinct(StringComparer.Ordinal).Count() == 1,
                "Concurrent workflow response changed.");

            Check(
                await Count(admin,
                    "SELECT count(*) FROM review_transition_action")
                    == before + 1,
                "Workflow replay duplicated state.");

            var differentKey = await ApiPostAsync(
                coordinator, path, body, key + "-OTHER", expected);

            Check(
                differentKey.Status == HttpStatusCode.Conflict,
                "Different key duplicated established action.");

            using var result =
                JsonDocument.Parse(responses[0].Body);

            Check(
                result.RootElement.GetProperty("state")
                    .GetString() == state &&
                result.RootElement.GetProperty("revision")
                    .GetInt32() == revision,
                "Unexpected committed workflow state.");

            return result.RootElement.Clone();
        }

        var recorded = await Apply(
            request, "M4-CHANGE-REQUEST",
            "0", 1, "awaiting_approved_change");

        var routed = await Apply(
            route, "M4-EIOD-ROUTE",
            "1", 2, "pending_eiod_review");

        foreach (var result in new[] { recorded, routed })
            Check(
                !result.GetProperty("authorizationChanged")
                    .GetBoolean() &&
                result.GetProperty("authorizationUnits")
                    .GetInt32() == 40 &&
                result.GetProperty("authorizationVersion")
                    .GetInt32() == 1 &&
                result.GetProperty("requestedFrequency")
                    .GetString() == "1x weekly",
                "T10 pending request changed authorization.");

        var conflict = await ApiPostAsync(
            coordinator, path, route,
            "M4-CHANGE-REQUEST", "1");

        Check(
            conflict.Status == HttpStatusCode.Conflict,
            "Cross-operation key conflict accepted.");

        Console.WriteLine("M4_CHANGE_REQUEST_ROUTING_PASS");

        var planned = await Apply(
            transition, "M4-TRANSITION-PLAN",
            "0", 1, "planned_notification_blocked");

        var schedule = planned.GetProperty("schedule");
        var notification = planned.GetProperty("notification");

        Check(
            schedule.GetProperty("federalWindow")
                .GetProperty("start").GetString() ==
                    "2026-06-04" &&
            schedule.GetProperty("federalWindow")
                .GetProperty("end").GetString() ==
                    "2026-12-04" &&
            schedule.GetProperty("newYorkGuidanceDate")
                .GetString() == "2026-11-04",
            "Persisted transition windows incorrect.");

        Check(
            !notification.GetProperty("notificationAllowed")
                .GetBoolean() &&
            notification.GetProperty("reason").GetString() ==
                "written_opt_out" &&
            notification.GetProperty("blockedWork")
                .EnumerateArray().Any(t =>
                    t.GetProperty("id").GetString() ==
                        "M4-CPSE-NOTIFICATION") &&
            notification.GetProperty("continuingWork")
                .EnumerateArray().Any(t =>
                    t.GetProperty("id").GetString() ==
                        "M4-FAMILY-PLANNING"),
            "Transition planning lost opt-out safeguards.");

        Check(
            Equals(authorizations, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(a) ORDER BY a.id,a.version
                )::text FROM "authorization" a
                """)) &&
            Equals(services, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(s) ORDER BY s.id
                )::text FROM service s
                """)) &&
            Equals(tasks, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(t) ORDER BY t.id
                )::text FROM task t
                """)) &&
            Equals(payments, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)),
            "Review or transition modified protected history.");

        Check(await Count(admin, """
            SELECT count(*) FROM audit_event
            WHERE action = 'record_review_transition_action'
            """) == auditBefore + 3,
            "Workflow action audit effects duplicated.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe','case_stage_evidence','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','review_transition_action','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','review_transition_action','DELETE')
            """),
            "Excessive runtime workflow privileges.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Review and transition audit chain invalid.");

        Console.WriteLine("M4_TRANSITION_PLANNING_PASS");
        Console.WriteLine("M4_PENDING_AUTHORIZATION_PRESERVATION_PASS");

        await VerifyAuthorizationApprovalAsync(
            admin, coordinator, biller, anonymous);
    }
}