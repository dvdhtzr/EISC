using System.Globalization;
using System.Net;
using System.Text.Json;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyReferralTasksAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        const string referral = "M4-REFERRAL-TASKS";

        // New fictional referral, independently provisioned
        // by the disposable acceptance fixture.
        await Execute(admin, """
            INSERT INTO person (
                agency_id,id,kind,verified_identity,
                display_name,birth_date,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-REFERRAL-CHILD','child',true,
                'Synthetic Referral Child','2024-04-15',
                'TEST',clock_timestamp());

            INSERT INTO "case" (
                agency_id,id,child_id,referral_date,
                assigned_coordinator_id,status,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-REFERRAL-TASKS',
                'M4-REFERRAL-CHILD','2026-09-03',
                'OSC-001','open',
                'TEST',clock_timestamp());

            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-REFERRAL-EVENTS',
                'M4-REFERRAL-TASKS','OSC-001',
                'coordinator','events',
                clock_timestamp(),'M3-REVIEWER',
                'TEST',clock_timestamp());
            """);

        var intakePath =
            $"/cases/{referral}/workflow/intake/tasks";

        var healthPath =
            $"/cases/{referral}/workflow/evaluation/followup";

        var noScope = await ApiPostAsync(
            coordinator,
            intakePath,
            new { },
            "M4-REFERRAL-NO-SCOPE",
            "0");

        Check(
            noScope.Status == HttpStatusCode.Forbidden,
            "Event-only scope authorized referral scheduling.");

        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            SELECT
                'AGY-A',
                'M4-REFERRAL-' || scope,
                'M4-REFERRAL-TASKS','OSC-001',
                'coordinator',scope,
                clock_timestamp(),'M3-REVIEWER',
                'TEST',clock_timestamp()
            FROM unnest(
                ARRAY['intake','evaluation']
            ) AS scopes(scope);
            """);

        var otherTasks = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(t) ORDER BY t.id
            )::text FROM task t
            WHERE case_id <> 'M4-REFERRAL-TASKS'
            """);

        var payments = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        async Task<JsonElement> Qualify(
            string path,
            string operation,
            string key,
            int expectedTaskCount)
        {
            var receiptsBefore = await Count(
                admin,
                "SELECT count(*) FROM stage_task_request");

            var tasksBefore = await Count(admin, """
                SELECT count(*) FROM task
                WHERE case_id = 'M4-REFERRAL-TASKS'
                """);

            var body = new { };

            var probes = new[]
            {
                (
                    Result: await ApiPostAsync(
                        anonymous, path, body, key, "0"),
                    Expected: 401
                ),
                (
                    Result: await ApiPostAsync(
                        biller, path, body, key, "0"),
                    Expected: 403
                ),
                (
                    Result: await ApiPostAsync(
                        coordinator,
                        path.Replace(referral, "M3-CASE"),
                        body, key, "0"),
                    Expected: 403
                ),
                (
                    Result: await ApiPostAsync(
                        coordinator, path, body, null, "0"),
                    Expected: 400
                ),
                (
                    Result: await ApiPostAsync(
                        coordinator, path, body, key, null),
                    Expected: 428
                ),
                (
                    Result: await ApiPostAsync(
                        coordinator, path, body, key, "1"),
                    Expected: 409
                )
            };

            foreach (var probe in probes)
                Check(
                    (int)probe.Result.Status == probe.Expected,
                    $"{operation}: expected {probe.Expected}, " +
                    $"received {(int)probe.Result.Status}: " +
                    probe.Result.Body);

            Check(
                await Count(admin,
                    "SELECT count(*) FROM stage_task_request")
                    == receiptsBefore &&
                await Count(admin, """
                    SELECT count(*) FROM task
                    WHERE case_id = 'M4-REFERRAL-TASKS'
                    """) == tasksBefore,
                "Rejected scheduling created business state.");

            var responses = await Task.WhenAll(
                Enumerable.Range(0, 4)
                    .Select(_ => ApiPostAsync(
                        coordinator,
                        path,
                        body,
                        key,
                        "0")));

            Check(
                responses.All(r =>
                    r.Status == HttpStatusCode.OK),
                "Stage task creation failed: " +
                string.Join(
                    " | ",
                    responses.Select(r =>
                        $"{(int)r.Status}:{r.Body}")));

            Check(
                responses.Select(r => r.Body)
                    .Distinct(StringComparer.Ordinal)
                    .Count() == 1,
                "Stage task response changed on replay.");

            var duplicate = await ApiPostAsync(
                coordinator,
                path,
                body,
                key + "-OTHER",
                "0");

            Check(
                duplicate.Status == HttpStatusCode.Conflict,
                "New key restarted an established schedule.");

            Check(
                await Count(admin,
                    "SELECT count(*) FROM stage_task_request")
                    == receiptsBefore + 1 &&
                await Count(admin, """
                    SELECT count(*) FROM task
                    WHERE case_id = 'M4-REFERRAL-TASKS'
                    """) == tasksBefore + expectedTaskCount,
                "Scheduling duplicated tasks or receipts.");

            using var result =
                JsonDocument.Parse(responses[0].Body);

            var root = result.RootElement;

            Check(
                root.GetProperty("operation").GetString() ==
                    operation &&
                root.GetProperty("version").GetInt32() == 1 &&
                root.GetProperty("tasks").GetArrayLength() ==
                    expectedTaskCount,
                "Unexpected stage task response.");

            return root.Clone();
        }

        var intake = await Qualify(
            intakePath,
            "start_referral_clock",
            "M4-REFERRAL-CLOCK",
            4);

        Check(
            intake.GetProperty("referralDate").GetString() ==
                "2026-09-03",
            "Referral clock anchor changed.");

        var dates = intake.GetProperty("tasks")
            .EnumerateArray()
            .ToDictionary(
                t => t.GetProperty("kind").GetString()!,
                t => t.GetProperty("dueLocalDate").GetString());

        Check(
            dates["initial_contact"] == "2026-09-04" &&
            dates["initial_appointment"] == "2026-09-09" &&
            dates["mde_packet"] == "2026-10-02" &&
            dates["referral_day_45"] == "2026-10-17",
            "Referral task deadlines are incorrect.");

        Check(
            intake.GetProperty("tasks")
                .EnumerateArray()
                .All(t =>
                    t.GetProperty("deadlineBasis")
                        .GetString()!
                        .Contains(
                            "anchor:2026-09-03",
                            StringComparison.Ordinal)),
            "Referral policy provenance missing.");

        var conflict = await ApiPostAsync(
            coordinator,
            healthPath,
            new { },
            "M4-REFERRAL-CLOCK",
            "0");

        Check(
            conflict.Status == HttpStatusCode.Conflict,
            "Conflicting cross-operation key accepted.");

        var health = await Qualify(
            healthPath,
            "assign_health_followup",
            "M4-REFERRAL-HEALTH",
            1);

        var followup = health.GetProperty("tasks")
            .EnumerateArray()
            .Single();

        Check(
            followup.GetProperty("kind").GetString() ==
                "obtain_signed_health_evidence" &&
            followup.GetProperty("dueLocalDate").GetString() ==
                "2026-10-02",
            "Evaluation follow-up deadline incorrect.");

        // Verify the tasks are visible through the actual
        // historical case API, not merely in write responses.
        var now = await RevenueNow(admin);

        using var historyResponse =
            await coordinator.GetAsync(
                $"/cases/{referral}?asOf=" +
                Uri.EscapeDataString(
                    now.ToString(
                        "O",
                        CultureInfo.InvariantCulture)));

        Check(
            historyResponse.StatusCode ==
                HttpStatusCode.OK,
            "Referral task history request failed.");

        using var history = JsonDocument.Parse(
            await historyResponse.Content.ReadAsStringAsync());

        var actualTasks = history.RootElement
            .GetProperty("tasks")
            .EnumerateArray()
            .ToArray();

        var expectedIds = intake.GetProperty("tasks")
            .EnumerateArray()
            .Select(t => t.GetProperty("id").GetString())
            .Append(followup.GetProperty("id").GetString())
            .ToHashSet(StringComparer.Ordinal);

        Check(
            actualTasks.Length == 5 &&
            actualTasks.All(t =>
                expectedIds.Contains(
                    t.GetProperty("id").GetString()) &&
                t.GetProperty("status").GetString() ==
                    "open" &&
                t.GetProperty("ownerId").GetString() ==
                    "OSC-001"),
            "Persisted referral task projection is incorrect.");

        // The existing DEMO-001 fixture already has qualified
        // signed health evidence. No new follow-up may be created.
        var unnecessary = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/workflow/evaluation/followup",
            new { },
            "M4-UNNECESSARY-HEALTH-TASK",
            "0");

        Check(
            unnecessary.Status == HttpStatusCode.Conflict,
            "Sufficient health evidence created a needless task.");

        Check(
            Equals(otherTasks, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(t) ORDER BY t.id
                )::text FROM task t
                WHERE case_id <> 'M4-REFERRAL-TASKS'
                """)) &&
            Equals(payments, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)),
            "Referral scheduling changed unrelated history.");

        Check(await True(admin, """
            SELECT count(*) = 2
            FROM audit_event
            WHERE action = 'schedule_stage_tasks'
            """),
            "Stage task audit effects duplicated.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'stage_task_request','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe',
                    'stage_task_request','DELETE')
            """),
            "Runtime can rewrite scheduling receipts.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Referral scheduling damaged the audit chain.");

        Console.WriteLine(
            "M4_REFERRAL_TASK_SCHEDULE_PASS");

        Console.WriteLine(
            "M4_EVALUATION_FOLLOWUP_PASS");

        await VerifyIntakeAdmissionAsync(
            admin, coordinator, biller, anonymous);
    }
}