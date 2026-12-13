using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record CoordinatorCaseSnapshot(
    string CaseId,
    string? ChildName,
    DateOnly ReferralDate,
    string Status,
    string TimeZone,
    string[] Scopes,
    DateTimeOffset KnownAt,
    CaseHistoryResult History);

public sealed partial class ScopedEventRepository
{
    public async Task<CoordinatorCaseSnapshot>
        ReadCoordinatorCaseAsync(
            RepositoryIdentity identity,
            string caseId,
            CancellationToken ct = default)
    {
        await using var db = Open(identity);

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        // Reuse the accepted historical projection,
        // including current case assignment, task ownership
        // and separate document access authorization.
        var history = await ReadCaseHistoryCoreAsync(
            db, identity, caseId, now, now, ct);

        var row = await db.Cases
            .AsNoTracking()
            .SingleAsync(c => c.Id == caseId, ct);

        var childName = await db.People
            .AsNoTracking()
            .Where(p =>
                p.Id == row.ChildId
                && p.Kind == "child"
                && p.VerifiedIdentity)
            .Select(p => p.DisplayName)
            .SingleOrDefaultAsync(ct);

        var timezone = await db.Agencies
            .AsNoTracking()
            .Where(a => a.Id == identity.AgencyId)
            .Select(a => a.IanaTz)
            .SingleAsync(ct);

        var scopes = await db.Assignments
            .AsNoTracking()
            .Where(a =>
                a.CaseId == caseId
                && a.AgencyUserId == identity.ActorId
                && a.Role == "coordinator"
                && a.Start <= now
                && (a.End == null || a.End > now))
            .Select(a => a.Scope)
            .Distinct()
            .OrderBy(scope => scope)
            .ToArrayAsync(ct);

        AddAudit(
            db,
            identity,
            "coordinator_workspace_read",
            "case",
            caseId,
            Hash(new
            {
                caseId,
                knownAt = now
            }),
            now);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new CoordinatorCaseSnapshot(
            row.Id,
            childName,
            row.ReferralDate,
            row.Status,
            timezone,
            scopes,
            now,
            history);
    }
}
