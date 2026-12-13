using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record WorkflowAdmissionCommand(
    string CaseId,
    string Operation,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record WorkflowAdmission(
    string JobId,
    string CaseId,
    string Operation,
    DateTimeOffset KnownAt);

public sealed record WorkflowJob(
    string Id,
    string CaseId,
    string ActorId,
    string Operation,
    string ExpectedVersion,
    string RequestHash,
    DateTimeOffset KnownAt)
{
    public string ToolKey => "workflow-v1-" + Id;
}

public sealed record WorkflowClaim(
    WorkflowJob Job,
    int Attempt,
    string Token,
    DateTimeOffset LeaseUntil);

public sealed record WorkflowJobStatus(
    string JobId,
    string CaseId,
    string Operation,
    string State,
    int Attempts,
    JsonElement? Result);

public sealed partial class ScopedEventRepository
{
    private static string WorkflowScope(string operation) =>
        operation switch
        {
            "start_referral_clock" => "intake",
            "assign_health_followup" => "evaluation",
            "plan_transition" => "transition",

            _ => throw new ArgumentException(
                "Operation is not in the worker catalog.")
        };

    private static async Task CheckWorkflowAccessAsync(
        EiscDbContext db,
        RepositoryIdentity identity,
        string caseId,
        string operation,
        DateTimeOffset now,
        bool requireOpen,
        CancellationToken ct)
    {
        await AuthorizeAsync(
            db, identity, caseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, caseId,
                WorkflowScope(operation), now, ct) ||
            !await db.Cases.AsNoTracking().AnyAsync(
                c => c.Id == caseId &&
                     c.AssignedCoordinatorId ==
                         identity.ActorId &&
                     (!requireOpen || c.Status == "open"),
                ct))
            throw new UnauthorizedAccessException(
                "Current workflow assignment required.");
    }

    private static async Task<WorkflowJob?> ReadJobAsync(
        EiscDbContext db,
        string id,
        CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'Id',id,
                'CaseId',case_id,
                'ActorId',actor_id,
                'Operation',operation,
                'ExpectedVersion',expected_version,
                'RequestHash',request_hash,
                'KnownAt',created_at
            )::text AS "Value"
            FROM workflow_job
            WHERE id = {id}
            """).SingleOrDefaultAsync(ct);

        return json is null
            ? null
            : JsonSerializer.Deserialize<WorkflowJob>(json)
                ?? throw new InvalidOperationException(
                    "Invalid durable workflow request.");
    }

    public async Task<WorkflowAdmission> EnqueueWorkflowAsync(
        RepositoryIdentity identity,
        WorkflowAdmissionCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        _ = WorkflowScope(command.Operation);

        if (command.IdempotencyKey.Length > 200)
            throw new ArgumentException(
                "Invalid workflow key.");

        if (command.ExpectedVersion != "0")
            throw new InvalidOperationException(
                "Initial workflow requires version zero.");

        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await CheckWorkflowAccessAsync(
            db, identity, command.CaseId,
            command.Operation, now, false, ct);

        var id = Hash(new
        {
            Contract = "workflow_admission_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new { identity, command });

        var existing = await ReadJobAsync(db, id, ct);

        if (existing is not null)
        {
            if (existing.RequestHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting workflow admission.");

            AddAudit(
                db, identity,
                "workflow_admission_replay",
                "workflow_job", id,
                requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return new WorkflowAdmission(
                id, existing.CaseId,
                existing.Operation, existing.KnownAt);
        }

        await CheckWorkflowAccessAsync(
            db, identity, command.CaseId,
            command.Operation, now, true, ct);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO workflow_job (
                agency_id,id,case_id,actor_id,
                operation,expected_version,request_hash,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{id},
                {command.CaseId},{identity.ActorId},
                {command.Operation},
                {command.ExpectedVersion},{requestHash},
                {identity.ActorId},{now})
            """, ct);

        AddAudit(
            db, identity,
            "workflow_admitted",
            "workflow_job", id, requestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new WorkflowAdmission(
            id, command.CaseId, command.Operation, now);
    }

    public async Task<WorkflowJobStatus> ReadWorkflowStatusAsync(
        RepositoryIdentity identity,
        string caseId,
        string jobId,
        CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        var job = await ReadJobAsync(db, jobId, ct);

        if (job is null ||
            job.CaseId != caseId ||
            job.ActorId != identity.ActorId)
            throw new UnauthorizedAccessException(
                "Workflow access denied.");

        await CheckWorkflowAccessAsync(
            db, identity, caseId,
            job.Operation, now, false, ct);

        var attempts = await db.Database.SqlQuery<int>(
            $"""
            SELECT COALESCE(max(attempt_no),0) AS "Value"
            FROM workflow_attempt
            WHERE job_id = {jobId}
            """).SingleAsync(ct);

        var state = await db.Database.SqlQuery<string>(
            $"""
            SELECT state AS "Value"
            FROM workflow_result
            WHERE job_id = {jobId}
            """).SingleOrDefaultAsync(ct);

        JsonElement? result = null;

        if (state is not null)
        {
            var json = await db.Database.SqlQuery<string>(
                $"""
                SELECT result_json::text AS "Value"
                FROM workflow_result
                WHERE job_id = {jobId}
                """).SingleAsync(ct);

            result = JsonSerializer.Deserialize<JsonElement>(
                json);
        }
        else
        {
            var active = await db.Database.SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1 FROM workflow_attempt
                    WHERE job_id = {jobId}
                      AND lease_until > {now}
                ) AS "Value"
                """).SingleAsync(ct);

            state = active ? "running" : "pending";
        }

        AddAudit(
            db, identity,
            "read_workflow_status",
            "workflow_job", jobId,
            job.RequestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new WorkflowJobStatus(
            jobId, caseId, job.Operation,
            state, attempts, result);
    }

    private async Task<RepositoryIdentity>
        RequireWorkflowWorkerAsync(
            EiscDbContext db,
            string workerId,
            CancellationToken ct)
    {
        var valid = await db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1 FROM user_account
                WHERE id = {workerId}
                  AND disabled_at IS NOT NULL
                  AND argon2_hash IS NULL
                  AND totp_secret IS NULL
                  AND roles =
                      ARRAY['workflow_worker']::text[]
            ) AS "Value"
            """).SingleAsync(ct);

        if (!valid)
            throw new UnauthorizedAccessException(
                "Provisioned worker system account required.");

        return new RepositoryIdentity(
            _agencyId, workerId, "system_workflow");
    }

    private static async Task StoreWorkflowTerminalAsync(
        EiscDbContext db,
        RepositoryIdentity worker,
        WorkflowJob job,
        int attempt,
        string state,
        string json,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO workflow_result (
                agency_id,job_id,attempt_no,worker_id,
                state,result_json,created_at)
            VALUES (
                {worker.AgencyId},{job.Id},{attempt},
                {worker.ActorId},{state},
                CAST({json} AS jsonb),{now})
            """, ct);

        AddAudit(
            db, worker,
            "workflow_" + state,
            "workflow_job", job.Id,
            job.RequestHash, now);

        await db.SaveChangesAsync(ct);
    }

    public async Task<WorkflowClaim?> ClaimWorkflowAsync(
        string workerId,
        int leaseSeconds = 120,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        if (leaseSeconds is < 1 or > 120)
            throw new ArgumentOutOfRangeException(
                nameof(leaseSeconds));

        // This is a worker system transaction. No fabricated
        // coordinator identity is used to open the repository.
        await using var db =
            new EiscDbContext(_options, _agencyId);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        var worker = await RequireWorkflowWorkerAsync(
            db, workerId, ct);

        var id = await db.Database.SqlQuery<string>(
            $"""
            SELECT j.id AS "Value"
            FROM workflow_job j
            WHERE NOT EXISTS (
                SELECT 1 FROM workflow_result r
                WHERE r.agency_id = j.agency_id
                  AND r.job_id = j.id)
              AND NOT EXISTS (
                SELECT 1 FROM workflow_attempt a
                WHERE a.agency_id = j.agency_id
                  AND a.job_id = j.id
                  AND a.lease_until > {now})
            ORDER BY j.created_at,j.id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        if (id is null)
        {
            await tx.CommitAsync(ct);
            return null;
        }

        var job = await ReadJobAsync(db, id, ct)
            ?? throw new InvalidOperationException(
                "Claimed workflow does not exist.");

        var priorAttempts =
            await db.Database.SqlQuery<int>(
                $"""
                SELECT COALESCE(max(attempt_no),0) AS "Value"
                FROM workflow_attempt
                WHERE job_id = {id}
                """).SingleAsync(ct);

        if (priorAttempts >= 3)
        {
            await StoreWorkflowTerminalAsync(
                db, worker, job, priorAttempts,
                "needs_review",
                """{"code":"recovery_limit_reached"}""",
                now, ct);

            await tx.CommitAsync(ct);
            return null;
        }

        var attempt = checked(priorAttempts + 1);
        var token = Guid.NewGuid().ToString("N");
        var until = now.AddSeconds(leaseSeconds);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO workflow_attempt (
                agency_id,job_id,attempt_no,token,
                worker_id,claimed_at,lease_until)
            VALUES (
                {_agencyId},{id},{attempt},{token},
                {workerId},{now},{until})
            """, ct);

        AddAudit(
            db, worker,
            "workflow_claimed",
            "workflow_job", id,
            Hash(new { job.RequestHash, attempt, token }),
            now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new WorkflowClaim(
            job, attempt, token, until);
    }

    public async Task<bool> FinishWorkflowAsync(
        string workerId,
        WorkflowClaim claim,
        string state,
        JsonElement result,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(claim);

        if (state is not (
                "succeeded" or "rejected" or "needs_review") ||
            result.ValueKind != JsonValueKind.Object)
            throw new ArgumentException(
                "Invalid workflow terminal result.");

        await using var db =
            new EiscDbContext(_options, _agencyId);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        var worker = await RequireWorkflowWorkerAsync(
            db, workerId, ct);

        var job = await ReadJobAsync(
            db, claim.Job.Id, ct);

        if (job is null || job != claim.Job)
            throw new UnauthorizedAccessException(
                "Claim request binding mismatch.");

        var current = await db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1 FROM workflow_attempt a
                WHERE a.job_id = {job.Id}
                  AND a.attempt_no = {claim.Attempt}
                  AND a.token = {claim.Token}
                  AND a.worker_id = {workerId}
                  AND a.lease_until > {now}
                  AND NOT EXISTS (
                      SELECT 1 FROM workflow_attempt successor
                      WHERE successor.agency_id = a.agency_id
                        AND successor.job_id = a.job_id
                        AND successor.attempt_no > a.attempt_no)
                  AND NOT EXISTS (
                      SELECT 1 FROM workflow_result r
                      WHERE r.agency_id = a.agency_id
                        AND r.job_id = a.job_id)
            ) AS "Value"
            """).SingleAsync(ct);

        if (!current)
        {
            await tx.CommitAsync(ct);
            return false;
        }

        await StoreWorkflowTerminalAsync(
            db, worker, job, claim.Attempt,
            state, result.GetRawText(), now, ct);

        await tx.CommitAsync(ct);
        return true;
    }
}