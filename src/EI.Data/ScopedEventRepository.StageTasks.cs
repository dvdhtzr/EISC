using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record StageTaskCommand(
    string CaseId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record ScheduledTaskItem(
    string Id,
    string Kind,
    DateTimeOffset DueAt,
    DateOnly DueLocalDate,
    string DeadlineBasis,
    string Status);

public sealed record StageTaskResult(
    string CaseId,
    string Operation,
    int Version,
    DateOnly ReferralDate,
    ScheduledTaskItem[] Tasks,
    DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    public async Task<StageTaskResult> ScheduleStageTasksAsync(
        RepositoryIdentity identity,
        string operation,
        StageTaskCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200)
            throw new ArgumentException(
                "Invalid idempotency key.");

        var scope = operation switch
        {
            "start_referral_clock" => "intake",
            "assign_health_followup" => "evaluation",

            _ => throw new ArgumentException(
                "Unknown stage task operation.")
        };

        await using var db = Open(identity);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, command.CaseId,
                scope, now, ct))
            throw new UnauthorizedAccessException(
                "Explicit stage assignment required.");

        var row = await db.Cases
            .AsNoTracking()
            .SingleAsync(
                c => c.Id == command.CaseId,
                ct);

        if (row.AssignedCoordinatorId != identity.ActorId)
            throw new UnauthorizedAccessException(
                "Current assigned coordinator required.");

        var receiptId = Hash(new
        {
            Operation = "schedule_stage_tasks_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new
        {
            identity,
            operation,
            command
        });

        var previousHash = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM stage_task_request
                WHERE id = {receiptId}
                """)
            .SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting stage task request.");

            var json = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM stage_task_request
                    WHERE id = {receiptId}
                    """)
                .SingleAsync(ct);

            var retained =
                JsonSerializer.Deserialize<StageTaskResult>(
                    json)
                ?? throw new InvalidOperationException(
                    "Invalid stage task receipt.");

            AddAudit(
                db, identity,
                "stage_task_replay",
                "case",
                command.CaseId,
                requestHash,
                now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        // Replay must be resolved before checking whether
        // the current case permits new operational writes.
        if (row.Status != "open")
            throw new OperationConflictException(
                "case_closed",
                "Closed case does not accept new task schedules.");

        if (command.ExpectedVersion != "0")
            throw new InvalidOperationException(
                "Initial stage task version must be zero.");

        if (await db.Database.SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM stage_task_request
                    WHERE case_id = {command.CaseId}
                      AND operation = {operation}
                ) AS "Value"
                """).SingleAsync(ct))
            throw new OperationConflictException(
                "followup_already_assigned",
                "Stage task schedule already established.");

        var record = new CaseRecord(
            row.Id,
            row.ChildId,
            row.EiNumber,
            row.ReferralDate,
            row.AssignedCoordinatorId,
            row.Status,
            new RecordStamp(
                row.AgencyId,
                row.CreatedAt,
                row.CreatedBy));

        var agency = await db.Agencies
            .AsNoTracking()
            .SingleAsync(ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            agency.IanaTz);

        var localToday = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(
                now, zone).DateTime);

        if (record.ReferralDate > localToday)
            throw new InvalidOperationException(
                "Referral date is in the future.");

        var requirements =
            new List<(string Kind, DeadlineResult Deadline)>();

        if (operation == "start_referral_clock")
        {
            var policyKnownAt = await ReferralClockKnownAtAsync(db, record.Id, record.Stamp.CreatedAt, now, ct);
            var deadlines = await BuildReferralClockAsync(db, record, policyKnownAt, ct);
            requirements.AddRange(deadlines.Select(d => (d.Activity, d)));
        }
        else
        {
            var blobs = await ReadStageEvidenceAsync(
                db,
                identity,
                record.Id,
                "signed_health_evidence",
                now,
                null,
                ct);

            var evidence = blobs.Select(blob =>
                new HealthEvidence(
                    identity.AgencyId,
                    record.Id,
                    blob,
                    blob,
                    true,
                    true));

            var decision =
                EvaluationRules.EvaluateHealthEvidence(
                    record,
                    evidence,
                    identity.ActorId);

            if (!decision.Blocked)
                throw new OperationConflictException(
                    "health_evidence_already_verified",
                    "Signed health evidence already sufficient.");

            var policyKnownAt = await ReferralClockKnownAtAsync(db, record.Id, record.Stamp.CreatedAt, now, ct);
            var packetPolicy =
                await LoadStagePolicyAsync(
                    db, "mde_packet",
                    record.ReferralDate, policyKnownAt, ct);

            // The health follow-up references the packet
            // deadline; it does not invent a new legal clock.
            var packetDeadline = CalendarRules.Evaluate(
                record.ReferralDate,
                record.ReferralDate,
                packetPolicy);

            requirements.Add((
                "obtain_signed_health_evidence",
                packetDeadline));
        }

        var scheduled = new List<ScheduledTaskItem>();

        foreach (var (kind, deadline) in requirements)
        {
            var basis = ReferralTaskBasis(deadline);
            var dueAt = ReferralTaskDue(deadline, zone);

            var existing = await db.Tasks
                .AsNoTracking()
                .Where(t =>
                    t.CaseId == command.CaseId &&
                    t.Kind == kind)
                .ToListAsync(ct);

            TaskRow task;

            if (existing.Count != 0)
            {
                if (existing.Count != 1 ||
                    existing[0].OwnerId != identity.ActorId ||
                    existing[0].ServiceId is not null ||
                    existing[0].Status != "open")
                    throw new InvalidOperationException(
                        "Existing task requires review.");

                task = existing[0];

                if (operation == "start_referral_clock" &&
                    (task.DueAt != dueAt ||
                     task.DeadlineBasis != basis))
                    throw new InvalidOperationException(
                        "Existing referral deadline differs.");
            }
            else
            {
                task = NewReferralTask(identity, command.CaseId,
                    kind, deadline, zone, now);

                db.Tasks.Add(task);
            }

            scheduled.Add(new ScheduledTaskItem(
                task.Id,
                task.Kind,
                task.DueAt,
                DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(
                        task.DueAt, zone).DateTime),
                task.DeadlineBasis,
                task.Status));
        }

        var result = new StageTaskResult(
            command.CaseId,
            operation,
            1,
            record.ReferralDate,
            scheduled.ToArray(),
            now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO stage_task_request (
                agency_id,id,case_id,operation,
                actor_id,request_hash,result_json,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.CaseId},{operation},
                {identity.ActorId},{requestHash},
                CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """,
            ct);

        AddAudit(
            db,
            identity,
            "schedule_stage_tasks",
            "case",
            command.CaseId,
            requestHash,
            now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}