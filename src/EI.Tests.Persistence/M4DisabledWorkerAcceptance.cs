using EI.Agents;
using EI.Data;
using EI.Worker;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM4DisabledWorkerAsync(
        NpgsqlConnection admin,
        string password,
        CallContext context,
        string sourceEventId)
    {
        const string workerActor = "M4-TEST-WORKER";
        const string legacyJob = "M4-LEGACY-DRAFT";

        // Only privileged disposable fixture preparation can
        // introduce a previously queued model job in M4.
        await Execute(admin, """
            INSERT INTO person (
                agency_id,id,kind,verified_identity,
                display_name,created_by,created_at)
            VALUES (
                'AGY-A','M4-WORKER-PERSON','staff',true,
                'Synthetic workflow worker',
                'SYNTHETIC-SEED',clock_timestamp());

            INSERT INTO user_account (
                agency_id,id,person_id,username,roles,
                disabled_at,created_by,created_at)
            VALUES (
                'AGY-A','M4-TEST-WORKER',
                'M4-WORKER-PERSON','synthetic-m4-worker',
                ARRAY['workflow_worker'],
                clock_timestamp(),
                'SYNTHETIC-SEED',clock_timestamp());

            INSERT INTO draft_job (
                agency_id,id,case_id,event_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-LEGACY-DRAFT',
                'DEMO-001','E01',
                'OSC-001',clock_timestamp());
            """);

        var auditBefore = await Count(
            admin, "SELECT count(*) FROM audit_event");

        var queuedBefore = await Count(
            admin, "SELECT count(*) FROM draft_job");

        var connection =
            Connection("eisc_m2_probe", password);

        var queue = new ScopedDraftQueue(
            connection, Agency);

        var drafting =
            new DisabledDraftingService(queue);

        // Actual MAF admissions, including concurrent replay.
        var admissions = await Task.WhenAll(
            Enumerable.Range(0, 4)
                .Select(_ => drafting.RejectAdmissionAsync(
                    context,
                    CaseId,
                    sourceEventId,
                    "M4-DRAFT-DISABLED-1")));

        Check(admissions.All(x => x.AiDisabled),
            "AI-disabled admission returned an invalid result.");

        Check(await Count(
                admin, "SELECT count(*) FROM draft_job")
              == queuedBefore,
            "Disabled admission enqueued model work.");

        await Reject<InvalidOperationException>(
            () => drafting.RejectAdmissionAsync(
                context,
                CaseId,
                "E02",
                "M4-DRAFT-DISABLED-1"));

        await Reject<UnauthorizedAccessException>(
            () => drafting.DropNextAsync(
                "OSC-001"));

        // Prove that an interrupted disposition transaction
        // cannot leave a committed terminal decision.
        await Reject<InvalidOperationException>(
            () => queue.DropNextAsync(
                workerActor,
                (_, _) => Task.FromResult(false)));

        Check(await Count(
                admin,
                "SELECT count(*) FROM draft_decision " +
                "WHERE disposition = 'dropped'") == 0,
            "Failed policy left a committed disposition.");

        // Run the actual BackgroundService implementation.
        // Its dispatch invokes the genuine MAF DraftingAgent.
        using (var worker = new DraftJobWorker(
            drafting, workerActor))
        {
            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(30));

            await worker.StartAsync(timeout.Token);

            try
            {
                while (!await True(admin, """
                    SELECT EXISTS (
                        SELECT 1 FROM draft_decision
                        WHERE job_id = 'M4-LEGACY-DRAFT'
                          AND disposition = 'dropped'
                          AND reason = 'ai_disabled'
                    )
                    """))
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

        // Recreate the repository and service, simulating
        // a new worker process without relying on memory.
        var restarted = new DisabledDraftingService(
            new ScopedDraftQueue(connection, Agency));

        Check(!await restarted.DropNextAsync(workerActor),
            "Restart reprocessed a terminal job.");

        Check(!await restarted.DropNextAsync(workerActor),
            "Repeated recovery changed a terminal job.");

        Check(await Count(admin,
                "SELECT count(*) FROM draft_decision")
              == 2,
            "Expected exactly two durable decisions.");

        Check(await Count(admin,
                "SELECT count(*) FROM draft_job")
              == queuedBefore,
            "Disabled workflow created a model job.");

        Check(await Count(admin,
                "SELECT count(*) FROM audit_event")
              == auditBefore + 2,
            "T08 requires exactly two audit events.");

        Check(await True(admin, """
            SELECT count(*) = 1
            FROM audit_event
            WHERE action =
                'draft_admission_rejected_ai_disabled'
              AND actor_id = 'OSC-001'
              AND purpose = 'coordination'
            """),
            "Admission rejection audit is missing.");

        Check(await Scalar(admin, """
            SELECT count(*) = 1
            FROM audit_event
            WHERE action =
                'draft_job_dropped_ai_disabled'
              AND actor_id = 'M4-TEST-WORKER'
              AND purpose = 'system_workflow'
              AND target_id = @job
            """, ("job", legacyJob)) is true,
            "Worker disposition audit is missing.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Disabled workflow damaged audit history.");

        // Direct runtime permission check: model jobs
        // cannot be added through the runtime database role.
        await using var runtime =
            new NpgsqlConnection(connection);

        await runtime.OpenAsync();

        await Execute(runtime,
            "SELECT set_config('eisc.agency_id','AGY-A',false)");

        try
        {
            await Execute(runtime, """
                INSERT INTO draft_job (
                    agency_id,id,case_id,event_id,
                    created_by,created_at)
                VALUES (
                    'AGY-A','FORBIDDEN-DRAFT',
                    'DEMO-001','E01',
                    'OSC-001',clock_timestamp())
                """);

            throw new InvalidOperationException(
                "Runtime model enqueue unexpectedly succeeded.");
        }
        catch (PostgresException error)
            when (error.SqlState == "42501")
        {
            // Expected least-privilege denial.
        }

        Console.WriteLine(
            "M4_DISABLED_WORKER_PERSISTENCE_PASS");
    }
}