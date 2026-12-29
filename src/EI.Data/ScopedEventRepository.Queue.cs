using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record QueueCase(
    string CaseId,
    string? ChildName,
    DateOnly ReferralDate,
    string Status);

public sealed record QueueTask(
    string TaskId,
    string CaseId,
    string? ServiceId,
    string Kind,
    DateTimeOffset DueAt,
    string DeadlineBasis,
    string Status,
    string Priority,
    string? Commitment = null);

public sealed record CoordinatorQueueSnapshot(
    DateTimeOffset KnownAt,
    string TimeZone,
    QueueCase[] Cases,
    QueueTask[] Tasks,
    QueueAttention[] Attention);

public sealed partial class ScopedEventRepository
{
    public async Task<CoordinatorQueueSnapshot>
        ReadWorkQueueAsync(
            RepositoryIdentity identity,
            CancellationToken ct = default)
    {
        await using var db = Open(identity);

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        var authorized = await db.UserAccounts
            .AsNoTracking()
            .AnyAsync(account =>
                account.Id == identity.ActorId
                && account.DisabledAt == null
                && account.Argon2Hash != null
                && account.TotpSecret != null
                && account.Roles.Contains("coordinator"),
                ct);

        if (!authorized)
            throw new UnauthorizedAccessException(
                "Coordinator queue access denied.");

        // An account role alone never grants case access.
        // Use exactly the existing coordinator event scope.
        var assignedCases = db.Cases
            .AsNoTracking()
            .Where(c => db.Assignments.Any(a =>
                a.CaseId == c.Id
                && a.AgencyUserId == identity.ActorId
                && a.Role == "coordinator"
                && a.Scope == "events"
                && a.Start <= now
                && (a.End == null || a.End > now)));

        var cases = await assignedCases
            .OrderBy(c => c.Id)
            .Select(c => new QueueCase(
                c.Id,
                db.People
                    .Where(p =>
                        p.Id == c.ChildId
                        && p.Kind == "child"
                        && p.VerifiedIdentity)
                    .Select(p => p.DisplayName)
                    .FirstOrDefault(),
                c.ReferralDate,
                c.Status))
            .ToArrayAsync(ct);

        var rows = await db.Tasks
            .AsNoTracking()
            .Where(t =>
                t.OwnerId == identity.ActorId
                && t.CreatedAt <= now
                && assignedCases.Any(c =>
                    c.Id == t.CaseId))
            .OrderBy(t => t.DueAt)
            .ThenBy(t => t.Id)
            .Select(t => new
            {
                t.Id,
                t.CaseId,
                t.ServiceId,
                t.Kind,
                t.DueAt,
                t.DeadlineBasis,
                t.Status
            })
            .ToArrayAsync(ct);

        var commitments = await ReadCommitmentsAsync(
            db, rows.Select(t => t.DeadlineBasis), ct);

        // Operational presentation priority only.
        // No statutory deadline or business-rule calculation
        // is changed by this categorization.
        var tasks = rows.Select(t => new QueueTask(
            t.Id,
            t.CaseId,
            t.ServiceId,
            t.Kind,
            t.DueAt,
            t.DeadlineBasis,
            t.Status,
            t.Status == "closed"
                ? "completed"
                : t.Status != "open"
                    ? "review"
                    : t.DueAt <= now
                        ? "overdue"
                        : t.DueAt <= now.AddHours(48)
                            ? "due_soon"
                            : "upcoming",
            commitments.GetValueOrDefault(t.DeadlineBasis)))
            .ToArray();

        var timezone = await db.Agencies
            .AsNoTracking()
            .Where(a => a.Id == identity.AgencyId)
            .Select(a => a.IanaTz)
            .SingleAsync(ct);

        var attention=await ReadCoordinationAttentionAsync(
            db,identity,cases,timezone,now,ct);

        AddAudit(
            db,
            identity,
            "work_queue_read",
            "agency",
            identity.AgencyId,
            Hash(new
            {
                identity.ActorId,
                knownAt = now,
                caseIds = cases.Select(c => c.CaseId),
                attention
            }),
            now);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new CoordinatorQueueSnapshot(
            now, timezone, cases, tasks, attention);
    }
}
