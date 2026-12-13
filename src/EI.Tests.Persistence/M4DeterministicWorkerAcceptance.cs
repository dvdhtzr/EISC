using System.Net;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Data;
using EI.Worker;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyDeterministicWorkerAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        const string queueCase = "M4-QUEUE-CASE";
        const string revokedCase = "M4-QUEUE-REVOKED";
        const string workerId = "M4-TEST-WORKER";

        // Distinct disposable referrals. No business task or
        // workflow result is pre-created by the fixture.
        await Execute(admin, """
            INSERT INTO person (
                agency_id,id,kind,verified_identity,
                display_name,birth_date,
                created_by,created_at)
            SELECT
                'AGY-A',id || '-CHILD','child',true,
                'Synthetic Worker Child','2024-03-04',
                'TEST',clock_timestamp()
            FROM unnest(
                ARRAY['M4-QUEUE-CASE','M4-QUEUE-REVOKED']
            ) AS cases(id);

            INSERT INTO "case" (
                agency_id,id,child_id,referral_date,
                assigned_coordinator_id,status,
                created_by,created_at)
            SELECT
                'AGY-A',id,id || '-CHILD','2026-09-03',
                'OSC-001','open','TEST',clock_timestamp()
            FROM unnest(
                ARRAY['M4-QUEUE-CASE','M4-QUEUE-REVOKED']
            ) AS cases(id);

            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            SELECT
                'AGY-A',id || '-' || scope,id,
                'OSC-001','coordinator',scope,
                clock_timestamp(),'M3-REVIEWER',
                'TEST',clock_timestamp()
            FROM unnest(
                ARRAY['M4-QUEUE-CASE','M4-QUEUE-REVOKED']
            ) AS cases(id)
            CROSS JOIN unnest(
                ARRAY['events','intake','evaluation','transition']
            ) AS scopes(scope);
            """);

        var connection = Connection(
            "eisc_m2_probe",
            RequiredEnvironment("EISC_M2_DB_PASSWORD"));

        var repository =
            new ScopedEventRepository(connection, Agency);

        var paymentBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        var draftBefore = await Count(
            admin, "SELECT count(*) FROM draft_job");

        var draftDecisionsBefore = await Count(
            admin, "SELECT count(*) FROM draft_decision");

        var path = $"/cases/{queueCase}/workflow/jobs";

        var intakeBody = new WorkflowAdmissionBody(
            "start_referral_clock");

        var probes = new[]
        {
            (
                Response: await ApiPostAsync(
                    anonymous, path, intakeBody,
                    "M4-WORKER-PROBE", "0"),
                Status: 401
            ),
            (
                Response: await ApiPostAsync(
                    biller, path, intakeBody,
                    "M4-WORKER-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    coordinator,
                    "/cases/M3-CASE/workflow/jobs",
                    intakeBody, "M4-WORKER-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, path, intakeBody,
                    null, "0"),
                Status: 400
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, path, intakeBody,
                    "M4-WORKER-PROBE", null),
                Status: 428
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, path, intakeBody,
                    "M4-WORKER-PROBE", "1"),
                Status: 409
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, path,
                    new WorkflowAdmissionBody("draft"),
                    "M4-WORKER-PROBE", "0"),
                Status: 400
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, path,
                    new WorkflowAdmissionBody("close_ei"),
                    "M4-WORKER-PROBE", "0"),
                Status: 400
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Response.Status == probe.Status,
                $"Expected {probe.Status}, received " +
                $"{(int)probe.Response.Status}: " +
                probe.Response.Body);

        Check(await Count(
            admin, "SELECT count(*) FROM workflow_job") == 0,
            "Rejected admission created a workflow.");

        async Task<string> Admit(
            string caseId,
            string operation,
            string key)
        {
            var responses = await Task.WhenAll(
                Enumerable.Range(0, 4)
                    .Select(_ => ApiPostAsync(
                        coordinator,
                        $"/cases/{caseId}/workflow/jobs",
                        new WorkflowAdmissionBody(operation),
                        key, "0")));

            Check(
                responses.All(
                    r => r.Status == HttpStatusCode.OK),
                "Queue admission failed: " +
                string.Join(" | ", responses.Select(
                    r => $"{(int)r.Status}:{r.Body}")));

            Check(
                responses.Select(r => r.Body)
                    .Distinct(StringComparer.Ordinal)
                    .Count() == 1,
                "Admission replay changed response.");

            using var parsed = JsonDocument.Parse(
                responses[0].Body);

            return parsed.RootElement
                .GetProperty("jobId").GetString()!;
        }

        async Task<JsonElement> ReadStatus(
            string caseId,
            string jobId)
        {
            using var response = await coordinator.GetAsync(
                $"/cases/{caseId}/workflow/jobs/{jobId}");

            var json =
                await response.Content.ReadAsStringAsync();

            Check(
                response.StatusCode == HttpStatusCode.OK,
                "Workflow status failed: " + json);

            using var parsed = JsonDocument.Parse(json);

            return parsed.RootElement.Clone();
        }

        var intakeId = await Admit(
            queueCase,
            "start_referral_clock",
            "M4-QUEUED-REFERRAL");

        Check(await Count(
            admin, "SELECT count(*) FROM workflow_job") == 1,
            "Concurrent admission duplicated a job.");

        var conflict = await ApiPostAsync(
            coordinator, path,
            new WorkflowAdmissionBody(
                "assign_health_followup"),
            "M4-QUEUED-REFERRAL", "0");

        Check(
            conflict.Status == HttpStatusCode.Conflict,
            "Conflicting queue key accepted.");

        var pending = await ReadStatus(queueCase, intakeId);

        Check(
            pending.GetProperty("state").GetString() ==
                "pending" &&
            pending.GetProperty("attempts").GetInt32() == 0,
            "New job is not pending.");

        using var wrongCase = await coordinator.GetAsync(
            $"/cases/M3-CASE/workflow/jobs/{intakeId}");

        using var noCertificate = await anonymous.GetAsync(
            $"{path}/{intakeId}");

        using var wrongRole = await biller.GetAsync(
            $"{path}/{intakeId}");

        Check(
            wrongCase.StatusCode == HttpStatusCode.Forbidden &&
            noCertificate.StatusCode ==
                HttpStatusCode.Unauthorized &&
            wrongRole.StatusCode == HttpStatusCode.Forbidden,
            "Unauthorized workflow status disclosed.");

        await Reject<UnauthorizedAccessException>(
            () => repository.ClaimWorkflowAsync("OSC-001"));

        // Claim one job, then commit its actual business
        // operation without recording worker completion.
        // This deliberately simulates the critical crash window.
        var abandoned = await repository.ClaimWorkflowAsync(
            workerId, leaseSeconds: 5)
            ?? throw new InvalidOperationException(
                "Initial workflow claim missing.");

        Check(
            abandoned.Job.Id == intakeId &&
            abandoned.Attempt == 1,
            "Unexpected initial workflow claim.");

        Check(
            await repository.ClaimWorkflowAsync(workerId)
                is null,
            "Active lease permitted a second claim.");

        var committed = await ApiPostAsync(
            coordinator,
            $"/cases/{queueCase}/workflow/intake/tasks",
            new { },
            abandoned.Job.ToolKey,
            abandoned.Job.ExpectedVersion);

        Check(
            committed.Status == HttpStatusCode.OK,
            "Interrupted business transaction failed: " +
            committed.Body);

        Check(await True(admin, """
            SELECT count(*) = 4 FROM task
            WHERE case_id = 'M4-QUEUE-CASE'
            """),
            "Business transaction did not create four tasks.");

        Check(await Count(
            admin, "SELECT count(*) FROM workflow_result") == 0,
            "Abandoned claim unexpectedly became terminal.");

        var evaluationId = await Admit(
            queueCase,
            "assign_health_followup",
            "M4-QUEUED-HEALTH");

        var transitionId = await Admit(
            queueCase,
            "plan_transition",
            "M4-QUEUED-TRANSITION");

        var revokedId = await Admit(
            revokedCase,
            "start_referral_clock",
            "M4-QUEUED-REVOKED");

        // Simulate an administrator withdrawing the
        // stage assignment after successful admission.
        await Execute(admin, """
            UPDATE assignment
            SET "end" = clock_timestamp()
            WHERE id = 'M4-QUEUE-REVOKED-intake'
            """);

        // A new service and worker instance recover solely
        // from persisted requests and claim attempts.
        var restartedRepository =
            new ScopedEventRepository(connection, Agency);

        var dispatcher = new DeterministicDispatchService(
            restartedRepository,
            new ScopedAccountRepository(connection, Agency));

        using (var worker =
            new DeterministicJobWorker(dispatcher, workerId))
        {
            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));

            await worker.StartAsync(timeout.Token);

            try
            {
                while (await Count(
                    admin,
                    "SELECT count(*) FROM workflow_result") != 4)
                {
                    if (worker.ExecuteTask is
                        { IsFaulted: true } failed)
                        await failed;

                    await Task.Delay(
                        TimeSpan.FromMilliseconds(100),
                        timeout.Token);
                }
            }
            finally
            {
                using var stop =
                    new CancellationTokenSource(
                        TimeSpan.FromSeconds(10));

                await worker.StopAsync(stop.Token);
            }
        }

        var recovered = await ReadStatus(queueCase, intakeId);

        Check(
            recovered.GetProperty("state").GetString() ==
                "succeeded" &&
            recovered.GetProperty("attempts").GetInt32() == 2,
            "Interrupted workflow did not recover.");

        using var original = JsonDocument.Parse(
            committed.Body);

        var recoveredTasks = recovered.GetProperty("result")
            .GetProperty("tasks")
            .EnumerateArray()
            .Select(t => t.GetProperty("id").GetString())
            .ToArray();

        var originalTasks = original.RootElement
            .GetProperty("tasks")
            .EnumerateArray()
            .Select(t => t.GetProperty("id").GetString())
            .ToArray();

        Check(
            recoveredTasks.SequenceEqual(originalTasks),
            "Recovery returned different business task IDs.");

        Check(await True(admin, """
            SELECT count(*) = 1
            FROM stage_task_request
            WHERE case_id = 'M4-QUEUE-CASE'
              AND operation = 'start_referral_clock'
            """),
            "Recovery duplicated the business receipt.");

        var evaluation = await ReadStatus(
            queueCase, evaluationId);

        var transition = await ReadStatus(
            queueCase, transitionId);

        Check(
            evaluation.GetProperty("state").GetString() ==
                "succeeded" &&
            evaluation.GetProperty("result")
                .GetProperty("tasks").GetArrayLength() == 1 &&
            transition.GetProperty("state").GetString() ==
                "succeeded" &&
            transition.GetProperty("result")
                .GetProperty("operation").GetString() ==
                    "plan_transition",
            "Multi-agent worker dispatch failed.");

        Check(await True(admin, """
            SELECT count(*) = 5 FROM task
            WHERE case_id = 'M4-QUEUE-CASE'
            """),
            "Recovery or multi-agent dispatch duplicated tasks.");

        Check(await True(admin, """
            SELECT count(*) = 0 FROM task
            WHERE case_id = 'M4-QUEUE-REVOKED'
            """),
            "Withdrawn assignment permitted business execution.");

        Check(
            Equals("rejected", await Scalar(
                admin,
                """
                SELECT state FROM workflow_result
                WHERE job_id = @id
                """,
                ("id", revokedId))),
            "Revoked authorization did not reject the job.");

        using var revokedRead = await coordinator.GetAsync(
            $"/cases/{revokedCase}/workflow/jobs/{revokedId}");

        Check(
            revokedRead.StatusCode == HttpStatusCode.Forbidden,
            "Withdrawn assignment permitted status access.");

        var staleResult = JsonSerializer.SerializeToElement(
            new { invalid = true });

        Check(
            !await repository.FinishWorkflowAsync(
                workerId, abandoned,
                "succeeded", staleResult),
            "Expired claim overwrote recovered completion.");

        Check(!await dispatcher.ProcessNextAsync(workerId),
            "Restart reprocessed a terminal workflow.");

        Check(await True(admin, """
            SELECT count(*) = 5 FROM workflow_attempt
            """),
            "Unexpected workflow claim count.");

        Check(await True(admin, """
            SELECT count(*) = 4 FROM workflow_job
            """),
            "Unexpected admitted job count.");

        Check(await True(admin, """
            SELECT count(*) = 3
            FROM workflow_result
            WHERE state = 'succeeded'
            """),
            "Unexpected successful workflow count.");

        Check(await True(admin, """
            SELECT count(*) = 4 FROM audit_event
            WHERE action = 'workflow_admitted'
              AND actor_id = 'OSC-001'
              AND purpose = 'coordination'
            """),
            "Requester audit attribution incorrect.");

        Check(await True(admin, """
            SELECT count(*) = 4 FROM audit_event
            WHERE action IN (
                'workflow_succeeded','workflow_rejected')
              AND actor_id = 'M4-TEST-WORKER'
              AND purpose = 'system_workflow'
            """),
            "Worker audit attribution incorrect.");

        Check(await True(admin, """
            SELECT NOT EXISTS (
                SELECT 1
                FROM unnest(
                    ARRAY[
                        'workflow_job',
                        'workflow_attempt',
                        'workflow_result'
                    ]
                ) AS tables(relation_name)
                WHERE has_table_privilege(
                    'eisc_m2_probe',
                    relation_name,'UPDATE')
                   OR has_table_privilege(
                    'eisc_m2_probe',
                    relation_name,'DELETE')
                   OR has_table_privilege(
                    'eisc_m2_probe',
                    relation_name,'TRUNCATE')
            )
            """),
            "Runtime can modify durable workflow history.");

        Check(
            await Count(admin,
                "SELECT count(*) FROM draft_job") ==
                    draftBefore &&
            await Count(admin,
                "SELECT count(*) FROM draft_decision") ==
                    draftDecisionsBefore,
            "Deterministic dispatch changed the AI queue.");

        Check(
            Equals(paymentBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)),
            "Worker changed financial history.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Worker orchestration damaged audit history.");

        // Test the bounded recovery path without invoking
        // another business action. All three claims expire.
        var exhaustedId = await Admit(
            queueCase,
            "start_referral_clock",
            "M4-QUEUE-EXHAUSTION");

        var taskCountBeforeExhaustion = await Count(
            admin, "SELECT count(*) FROM task");

        WorkflowClaim? lastExpired = null;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            lastExpired =
                await repository.ClaimWorkflowAsync(
                    workerId, leaseSeconds: 1)
                ?? throw new InvalidOperationException(
                    "Recovery attempt was not admitted.");

            Check(
                lastExpired.Job.Id == exhaustedId &&
                lastExpired.Attempt == attempt,
                "Incorrect bounded recovery attempt.");

            await Task.Delay(
                TimeSpan.FromMilliseconds(1250));
        }

        Check(
            await repository.ClaimWorkflowAsync(workerId)
                is null,
            "Exhausted job received a fourth claim.");

        var exhausted = await ReadStatus(
            queueCase, exhaustedId);

        Check(
            exhausted.GetProperty("state").GetString() ==
                "needs_review" &&
            exhausted.GetProperty("attempts").GetInt32() == 3 &&
            exhausted.GetProperty("result")
                .GetProperty("code").GetString() ==
                    "recovery_limit_reached",
            "Recovery exhaustion disposition incorrect.");

        Check(
            lastExpired is not null &&
            !await repository.FinishWorkflowAsync(
                workerId,
                lastExpired,
                "succeeded",
                staleResult),
            "Expired claim replaced the exhaustion outcome.");

        Check(
            !await dispatcher.ProcessNextAsync(workerId),
            "Terminal exhausted job was reprocessed.");

        Check(
            await Count(admin, "SELECT count(*) FROM task") ==
                taskCountBeforeExhaustion,
            "Recovery exhaustion created business tasks.");

        Console.WriteLine(
            "M4_WORKFLOW_RECOVERY_LIMIT_PASS");

        // Synthetic fixture state change only. This test
        // exercises existing authorized replay after closure,
        // not the business process for approving EI closure.
        await Execute(admin, """
            UPDATE "case"
            SET status = 'closed'
            WHERE id = 'M4-QUEUE-CASE'
            """);

        try
        {
            var closedReplay = await ApiPostAsync(
                coordinator,
                $"/cases/{queueCase}/workflow/intake/tasks",
                new { },
                abandoned.Job.ToolKey,
                abandoned.Job.ExpectedVersion);

            Check(
                closedReplay.Status == HttpStatusCode.OK &&
                closedReplay.Body == committed.Body,
                "Closure changed the retained task response.");

            var newSchedule = await ApiPostAsync(
                coordinator,
                $"/cases/{queueCase}/workflow/intake/tasks",
                new { },
                "M4-NEW-CLOSED-SCHEDULE",
                "0");

            Check(
                newSchedule.Status == HttpStatusCode.Conflict,
                "Closed case permitted a new schedule.");
        }
        finally
        {
            await Execute(admin, """
                UPDATE "case"
                SET status = 'open'
                WHERE id = 'M4-QUEUE-CASE'
                """);
        }

        Check(
            await Count(admin, "SELECT count(*) FROM task") ==
                taskCountBeforeExhaustion,
            "Closed-case replay changed task history.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Residual worker probes damaged audit history.");

        Console.WriteLine(
            "M4_CLOSED_CASE_STAGE_REPLAY_PASS");

        Console.WriteLine(
            "M4_DURABLE_WORKFLOW_ADMISSION_PASS");

        Console.WriteLine(
            "M4_DETERMINISTIC_WORKER_DISPATCH_PASS");

        Console.WriteLine(
            "M4_WORKFLOW_INTERRUPTION_RECOVERY_PASS");

        Console.WriteLine(
            "M4_WORKFLOW_REAUTHORIZATION_PASS");

        Console.WriteLine(
            "M4_WORKFLOW_STALE_CLAIM_PASS");
    }
}