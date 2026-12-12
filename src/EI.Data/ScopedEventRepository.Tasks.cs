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

        if (command.ExpectedVersion != "1" ||
            task.Status != "open" ||
            task.ClosingEvidenceEventId is not null)
            throw new InvalidOperationException(
                "Expected open task version does not match.");

        // Generic attestation cannot close first-visit,
        // clinical, consent or signed-evidence tasks.
        if (task.Kind != "coordinator_followup" ||
            !task.Id.StartsWith(
                "followup-", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Task requires a different evidence workflow.");

        var sourceEventId =
            task.Id["followup-".Length..];

        if (!task.DeadlineBasis.StartsWith(
                "event_commitment:" + sourceEventId + ":",
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Task source provenance is invalid.");

        var source = await db.Events
            .AsNoTracking()
            .SingleOrDefaultAsync(
                e => e.Id == sourceEventId &&
                     e.CaseId == command.CaseId,
                ct);

        var evidence = await db.Events
            .AsNoTracking()
            .SingleOrDefaultAsync(
                e => e.Id == command.EvidenceEventId &&
                     e.CaseId == command.CaseId &&
                     e.AuthorId == identity.ActorId,
                ct);

        if (source is null ||
            evidence is null ||
            evidence.Kind != "coordinator_followup_completed" ||
            evidence.StKnownAt <= source.StKnownAt ||
            evidence.BtEffectiveAt < source.BtEffectiveAt)
            throw new InvalidOperationException(
                "Completion evidence does not match the task.");

        var superseded = await db.Events.AnyAsync(
            e => e.CaseId == command.CaseId &&
                 (e.PrevEventId == sourceEventId ||
                  e.PrevEventId == command.EvidenceEventId),
            ct);

        if (superseded)
            throw new InvalidOperationException(
                "Current completion and source evidence required.");

        var domainEvidence =
            EventMapping.ToDomain(evidence);

        // The actor records an explicit structured task
        // reference. Free-text matching is not authority.
        var confirmedCompletion =
            domainEvidence.ConfirmedFacts.Any(
                f => f.Id == task.Id &&
                     (f.AttributedTo == identity.ActorId ||
                      f.AttributedTo == "osc"));

        if (!confirmedCompletion)
            throw new InvalidOperationException(
                "Explicit task completion fact required.");

        var used = await db.TaskCloseEvidenceUsedAsync(
            command.EvidenceEventId, ct);

        if (used)
            throw new InvalidOperationException(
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
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.CaseId},{task.Id},{evidence.Id},
                {identity.ActorId},{requestHash},
                CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """,
            ct);

        task.Status = "closed";
        task.ClosingEvidenceEventId = evidence.Id;

        AddAudit(
            db,
            identity,
            "close_followup_task",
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
                task.OwnerId,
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

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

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
        string evidenceEventId,
        CancellationToken ct) =>
        await db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1
                FROM task_close_receipt
                WHERE event_id = {evidenceEventId}
            ) AS "Value"
            """).SingleAsync(ct);
}