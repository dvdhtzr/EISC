using System.Text.Json;
using EI.Domain;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record TaskCloseCommand(
    string CaseId,
    string TaskId,
    string EvidenceEventId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record TaskCloseResult(
    string CaseId,
    string TaskId,
    string Status,
    string EvidenceEventId,
    int Version,
    DateTimeOffset ClosedAt);

public sealed record TaskHistoryItem(
    string Id,
    string Kind,
    string OwnerId,
    string? ServiceId,
    DateTimeOffset DueAt,
    string DeadlineBasis,
    string Status,
    string? ClosingEvidenceEventId,
    int Version);

public sealed record CaseHistoryResult(
    string CaseId,
    DateTimeOffset AsOf,
    CaseEvent[] Events,
    TaskHistoryItem[] Tasks,
    PlanHistoryItem[] Plans,
    ConsentHistoryItem[] Consents);

public sealed partial class ScopedEventRepository
{
    public async Task<TaskCloseResult> CloseFollowupAsync(
        RepositoryIdentity identity,
        TaskCloseCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.TaskId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.EvidenceEventId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200)
            throw new ArgumentException(
                "Idempotency key is too long.");

        await using var db = Open(identity);

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        var task = await db.Tasks.SingleOrDefaultAsync(
            t => t.Id == command.TaskId &&
                 t.CaseId == command.CaseId &&
                 t.OwnerId == identity.ActorId,
            ct);

        if (task is null)
            throw new UnauthorizedAccessException(
                "Task access denied.");

        var intake = IsMilestoneTask(task.Kind);
        if (intake && !await HasDocumentScopeAsync(db, identity, command.CaseId, "intake", now, ct))
            throw new UnauthorizedAccessException("Explicit intake assignment required.");

        var receiptId = Hash(new
        {
            Operation = "close_followup_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new
        {
            identity,
            command
        });

        var previousHash = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM task_close_receipt
                WHERE id = {receiptId}
                """)
            .SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting task closure request.");

            var json = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM task_close_receipt
                    WHERE id = {receiptId}
                    """)
                .SingleAsync(ct);

            var retained =
                JsonSerializer.Deserialize<TaskCloseResult>(json)
                ?? throw new InvalidOperationException(
                    "Task receipt is invalid.");

            AddAudit(
                db,
                identity,
                "task_close_replay",
                "task",
                task.Id,
                requestHash,
                now);

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return retained;
        }

        if (task.Status == "closed")
            throw new OperationConflictException(
                "task_already_closed",
                "Task is already closed.");

        if (command.ExpectedVersion != "1" ||
            task.Status != "open" ||
            task.ClosingEvidenceEventId is not null)
            throw new InvalidOperationException(
                "Expected open task version does not match.");

        var evidence = await db.Events
            .AsNoTracking()
            .SingleOrDefaultAsync(
                e => e.Id == command.EvidenceEventId &&
                     e.CaseId == command.CaseId,
                ct);

        if (evidence is null ||
            evidence.BtEffectiveAt > now ||
            evidence.StKnownAt > now)
            throw new InvalidOperationException(
                "Current completion evidence required.");

        if (await db.Events.AnyAsync(
                e => e.CaseId == command.CaseId &&
                     e.PrevEventId == evidence.Id,
                ct))
            throw new OperationConflictException(
                "evidence_superseded",
                "Completion evidence has been superseded.");

        string? stageEvidenceId = null;

        if (task.Kind == "coordinator_followup")
        {
            if (!task.Id.StartsWith(
                    "followup-", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Task provenance is invalid.");

            var sourceEventId =
                task.Id["followup-".Length..];

            if (!task.DeadlineBasis.StartsWith(
                    "event_commitment:" +
                        sourceEventId + ":",
                    StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Task source provenance is invalid.");

            var source = await db.Events
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    e => e.Id == sourceEventId &&
                         e.CaseId == command.CaseId,
                    ct);

            if (source is null ||
                evidence.AuthorId != identity.ActorId ||
                evidence.Kind !=
                    "coordinator_followup_completed" ||
                evidence.StKnownAt <= source.StKnownAt ||
                evidence.BtEffectiveAt <
                    source.BtEffectiveAt)
                throw new InvalidOperationException(
                    "Completion evidence does not match task.");

            await RequireCurrentCommitmentAsync(
                db, source,
                task.DeadlineBasis[(CommitmentBasis.Length +
                    sourceEventId.Length + 1)..], ct);

            var domainEvidence =
                EventMapping.ToDomain(evidence);

            if (!domainEvidence.ConfirmedFacts.Any(
                    f => f.Id == task.Id &&
                         (f.AttributedTo == identity.ActorId ||
                          f.AttributedTo == "osc")))
                throw new InvalidOperationException(
                    "Explicit task completion fact required.");
        }
        else if (intake)
        {
            stageEvidenceId = await db.Database.SqlQuery<string>(
                $"""
                SELECT COALESCE(eisc_intake_completion_review({task.Id},{evidence.Id},{identity.ActorId}),'') AS "Value"
                """).SingleAsync(ct);
            if (string.IsNullOrEmpty(stageEvidenceId))
                throw new OperationConflictException("independent_review_required",
                    "Exact independent intake review required.");
        }
        else
        {
            var firstVisit =
                task.Kind == "confirm_first_visit";

            var health =
                task.Kind ==
                    "obtain_signed_health_evidence";

            if ((!firstVisit && !health) ||
                (firstVisit &&
                 evidence.Kind != "first_visit") ||
                (health &&
                 evidence.Kind !=
                     "signed_health_evidence_received") ||
                evidence.SourceBlobId is null)
                throw new OperationConflictException(
                    "independent_review_required",
                    "Specialized completion evidence required.");

            var scope = firstVisit
                ? "staffing"
                : "evaluation";

            var evidenceKind = firstVisit
                ? "verified_first_visit"
                : "signed_health_evidence";

            if (!await HasDocumentScopeAsync(
                    db, identity,
                    command.CaseId, scope, now, ct))
                throw new UnauthorizedAccessException(
                    "Explicit specialized task scope required.");

            if (firstVisit)
            {
                if (task.ServiceId is null ||
                    evidence.StartTs is null ||
                    evidence.EndTs is null ||
                    evidence.EndTs <= evidence.StartTs ||
                    evidence.EndTs > now)
                    throw new InvalidOperationException(
                        "Actual first-visit interval required.");

                var service = await db.Services
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        s => s.CaseId == command.CaseId &&
                             s.Id == task.ServiceId,
                        ct);

                if (service is null ||
                    service.FirstVisitOn is not null ||
                    service.Discipline ==
                        "service_coordination")
                    throw new InvalidOperationException(
                        "First-visit service binding invalid.");

                var alreadyConfirmed = await db.Database
                    .SqlQuery<bool>(
                        $"""
                        SELECT EXISTS (
                            SELECT 1
                            FROM task_close_receipt r
                            JOIN task t
                              ON t.agency_id = r.agency_id
                             AND t.id = r.task_id
                            WHERE t.case_id = {command.CaseId}
                              AND t.service_id = {task.ServiceId}
                              AND t.kind = 'confirm_first_visit'
                        ) AS "Value"
                        """).SingleAsync(ct);

                if (alreadyConfirmed)
                    throw new OperationConflictException(
                        "first_visit_already_confirmed",
                        "First visit already confirmed.");
            }

            var registrations = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT e.id AS "Value"
                    FROM case_stage_evidence e
                    JOIN blob b
                      ON b.agency_id = e.agency_id
                     AND b.id = e.blob_id
                    JOIN user_account u
                      ON u.agency_id = e.agency_id
                     AND u.id = e.reviewer_id
                    WHERE e.case_id = {command.CaseId}
                      AND e.kind = {evidenceKind}
                      AND e.event_id = {evidence.Id}
                      AND e.blob_id = {evidence.SourceBlobId}
                      AND COALESCE(e.service_id,'') =
                          {task.ServiceId ?? ""}
                      AND e.created_at <= {now}
                      AND b.bucket = 'originals'
                      AND b.superseded_at IS NULL
                      AND u.id <> {identity.ActorId}
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'supervisor' = ANY(u.roles)
                      AND EXISTS (
                          SELECT 1 FROM assignment a
                          WHERE a.agency_id = e.agency_id
                            AND a.case_id = e.case_id
                            AND a.agency_user_id = u.id
                            AND a.role = 'supervisor'
                            AND a.scope = 'documents_review'
                            AND a."start" <= {now}
                            AND (
                                a."end" IS NULL OR
                                a."end" > {now})
                      )
                    """)
                .ToListAsync(ct);

            if (registrations.Count != 1)
                throw new OperationConflictException(
                    "independent_review_required",
                    "Exact independent evidence registration required.");

            stageEvidenceId = registrations[0];

            var registrationUsed = await db.Database
                .SqlQuery<bool>(
                    $"""
                    SELECT EXISTS (
                        SELECT 1
                        FROM task_close_receipt
                        WHERE stage_evidence_id =
                            {stageEvidenceId}
                    ) AS "Value"
                    """).SingleAsync(ct);

            if (registrationUsed)
                throw new OperationConflictException(
                    "evidence_already_used",
                    "Evidence registration already consumed.");
        }

        var used = await db.TaskCloseEvidenceUsedAsync(
            command.EvidenceEventId, task.Kind, ct);

        if (used)
            throw new OperationConflictException(
                "evidence_already_used",
                "Completion evidence has already been used.");

        var result = new TaskCloseResult(
            command.CaseId,
            task.Id,
            "closed",
            evidence.Id,
            2,
            now);

        var resultJson = JsonSerializer.Serialize(result);

        // Receipt first, then the narrowly permitted task
        // transition. Everything remains in one transaction.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO task_close_receipt (
                agency_id,id,case_id,task_id,event_id,
                actor_id,request_hash,result_json,
                stage_evidence_id,created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.CaseId},{task.Id},{evidence.Id},
                {identity.ActorId},{requestHash},
                CAST({resultJson} AS jsonb),
                NULLIF({stageEvidenceId ?? ""},''),
                {identity.ActorId},{now})
            """,
            ct);

        task.Status = "closed";
        task.ClosingEvidenceEventId = evidence.Id;

        AddAudit(
            db,
            identity,
            stageEvidenceId is null
                ? "close_followup_task"
                : "close_specialized_task",
            "task",
            task.Id,
            requestHash,
            now);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return result;
    }

    public async Task<CaseHistoryResult> ReadCaseHistoryAsync(
        RepositoryIdentity identity,
        string caseId,
        DateTimeOffset asOf,
        CancellationToken ct = default)
    {
        await using var db = Open(identity);

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        var result = await ReadCaseHistoryCoreAsync(
            db, identity, caseId, asOf, now, ct);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return result;
    }

    private async Task<CaseHistoryResult>
        ReadCaseHistoryCoreAsync(
            EiscDbContext db,
            RepositoryIdentity identity,
            string caseId,
            DateTimeOffset asOf,
            DateTimeOffset now,
            CancellationToken ct)
    {
        await AuthorizeAsync(
            db, identity, caseId, now, ct);

        asOf = asOf.ToUniversalTime();

        if (asOf > now)
            throw new ArgumentOutOfRangeException(
                nameof(asOf));

        var events = await db.Events
            .FromSqlInterpolated(
                $"SELECT * FROM effective_as_of({caseId}, {asOf})")
            .AsNoTracking()
            .OrderBy(e => e.BtEffectiveAt)
            .ThenBy(e => e.Id)
            .ToListAsync(ct);

        if (!await HasDocumentScopeAsync(db,identity,caseId,"intake",now,ct))
            events.RemoveAll(IsReferralExceptionSource);

        // This projection is intentionally limited to tasks
        // owned by the authenticated coordinator.
        var tasks = await db.Tasks
            .AsNoTracking()
            .Where(t =>
                t.CaseId == caseId &&
                t.OwnerId == identity.ActorId &&
                t.CreatedAt <= asOf)
            .OrderBy(t => t.DueAt)
            .ThenBy(t => t.Id)
            .ToListAsync(ct);

        var laterClosures = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT task_id AS "Value"
                FROM task_close_receipt
                WHERE case_id = {caseId}
                  AND created_at > {asOf}
                """)
            .ToListAsync(ct);

        var laterClosureIds =
            laterClosures.ToHashSet(
                StringComparer.Ordinal);

        // Seeded tasks may already be closed without an M4
        // receipt. Their original evidence still determines
        // whether closure was known at the requested time.
        var closingEventIds = tasks
            .Where(t => t.ClosingEvidenceEventId != null)
            .Select(t => t.ClosingEvidenceEventId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var laterEvidence = await db.Events
            .AsNoTracking()
            .Where(e =>
                e.CaseId == caseId &&
                closingEventIds.Contains(e.Id) &&
                e.StKnownAt > asOf)
            .Select(e => e.Id)
            .ToListAsync(ct);

        var laterEvidenceIds =
            laterEvidence.ToHashSet(
                StringComparer.Ordinal);

        // Current scope still limits the task list. For an earlier time, the
        // immutable transfer receipts supply the owner that was then recorded.
        var historicalOwnersJson = await db.Database.SqlQuery<string>($"""
            SELECT eisc_reassignment_owners_as_of({caseId},{identity.ActorId},{asOf})::text AS "Value"
            """).SingleAsync(ct);
        var historicalOwners = JsonSerializer.Deserialize<Dictionary<string,string>>(historicalOwnersJson)
            ?? throw new InvalidOperationException("Missing historical ownership projection.");

        var projected = tasks.Select(task =>
        {
            var notYetClosed =
                laterClosureIds.Contains(task.Id) ||
                (task.ClosingEvidenceEventId is { } id &&
                 laterEvidenceIds.Contains(id));

            var status = notYetClosed
                ? "open"
                : task.Status;

            return new TaskHistoryItem(
                task.Id,
                task.Kind,
                historicalOwners.GetValueOrDefault(task.Id,task.OwnerId),
                task.ServiceId,
                task.DueAt,
                task.DeadlineBasis,
                status,
                notYetClosed
                    ? null
                    : task.ClosingEvidenceEventId,
                status == "closed" ? 2 : 1);
        }).ToArray();

        var plans = await ReadPlansAsync(
            db, identity, caseId, asOf, now, ct);

        var consents = await ReadConsentsAsync(
            db, identity, caseId, asOf, now, ct);

        AddAudit(
            db,
            identity,
            "read_case_history",
            "case",
            caseId,
            Hash(new { caseId, asOf }),
            now);

        return new CaseHistoryResult(
            caseId,
            asOf,
            events.Select(EventMapping.ToDomain).ToArray(),
            projected,
            plans,
            consents);
    }
}

internal static class TaskReceiptQueries
{
    internal static async Task<bool> TaskCloseEvidenceUsedAsync(
        this EiscDbContext db,
        string evidenceEventId, string taskKind,
        CancellationToken ct) =>
        await db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1
                FROM task_close_receipt r
                JOIN task t ON t.agency_id=r.agency_id AND t.id=r.task_id
                WHERE r.event_id = {evidenceEventId}
                  AND NOT ({taskKind} IN ('initial_contact','initial_appointment')
                    AND t.kind IN ('initial_contact','initial_appointment') AND t.kind<> {taskKind})
            ) AS "Value"
            """).SingleAsync(ct);
}
