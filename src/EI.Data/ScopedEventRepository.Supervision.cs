using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record SupervisionTask(string TaskId,string Kind,string RecordedOwnerId,
    DateTimeOffset DueAt,string DeadlineBasis,bool Overdue,bool Blocked,string? ServiceId);
public sealed record SupervisionCase(string CaseId,DateOnly ReferralDate,string? PrimaryId,
    string AssignmentStatus,SupervisionTask[] Tasks);
public sealed record SupervisionSnapshot(DateTimeOffset KnownAt,string TimeZone,SupervisionCase[] Cases);

public sealed partial class ScopedEventRepository
{
    public async Task<SupervisionSnapshot> ReadSupervisionQueueAsync(
        RepositoryIdentity identity,CancellationToken ct=default)
    {
        await using var db=Open(identity,"audit");
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var now=await InitializeAsync(db,ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"eisc:browser-auth:"+identity.AgencyId},0))",ct);
        if (!await db.UserAccounts.AsNoTracking().AnyAsync(u=>u.Id==identity.ActorId &&
            u.DisabledAt==null && u.Argon2Hash!=null && u.TotpSecret!=null &&
            u.Roles.Contains("supervisor"),ct))
            throw new UnauthorizedAccessException("Supervision queue access denied.");

        // An audit role, ordinary document-review assignment or emergency grant alone
        // does not authorize operational attention. Only the exact dedicated case scope.
        var assigned=db.Cases.AsNoTracking().Where(c=>c.Status=="open" && c.CreatedAt<=now &&
            db.Assignments.Any(a=>a.CaseId==c.Id && a.AgencyUserId==identity.ActorId &&
                a.Role=="supervisor" && a.Scope=="coordination_assignment" &&
                a.CreatedAt<=now && a.Start<=now && (a.End==null || a.End>now)));
        var cases=await assigned.OrderBy(c=>c.Id).Select(c=>new {
            CaseId=c.Id,c.ReferralDate,PrimaryId=c.AssignedCoordinatorId,
            Authorized=c.AssignedCoordinatorId!=null &&
                db.UserAccounts.Any(u=>u.Id==c.AssignedCoordinatorId && u.DisabledAt==null &&
                    u.Argon2Hash!=null && u.TotpSecret!=null && u.Roles.Contains("coordinator")) &&
                db.Assignments.Any(a=>a.CaseId==c.Id && a.AgencyUserId==c.AssignedCoordinatorId &&
                    a.Role=="coordinator" && a.Scope=="events" && a.CreatedAt<=now &&
                    a.Start<=now && (a.End==null || a.End>now))
        }).ToArrayAsync(ct);
        var tasks=await db.Tasks.AsNoTracking().Where(t=>t.Status=="open" && t.CreatedAt<=now &&
            (t.Kind=="confirm_first_visit" || t.ServiceId==null && (t.Kind=="initial_contact" || t.Kind=="initial_appointment" ||
            t.Kind=="referral_day_45" || t.Kind=="coordinator_followup")) &&
            assigned.Any(c=>c.Id==t.CaseId))
            .OrderBy(t=>t.DueAt).ThenBy(t=>t.Id).Select(t=>new {
                t.CaseId,t.Id,t.Kind,t.ServiceId,t.OwnerId,t.DueAt,t.DeadlineBasis,
                HasScope=db.Assignments.Any(a=>a.CaseId==t.CaseId && a.AgencyUserId==t.OwnerId &&
                    a.Role=="coordinator" && a.Scope==(t.Kind=="coordinator_followup"?"events":
                        t.Kind=="confirm_first_visit"?"staffing":"intake") &&
                    a.CreatedAt<=now && a.Start<=now && (a.End==null || a.End>now))
            }).ToArrayAsync(ct);
        var rows=cases.Select(c=>new SupervisionCase(c.CaseId,c.ReferralDate,c.PrimaryId,
            c.PrimaryId==null?"unassigned":c.Authorized?"assigned":"blocked",
            tasks.Where(t=>t.CaseId==c.CaseId).Select(t=>new SupervisionTask(t.Id,t.Kind,t.OwnerId,
                t.DueAt,t.DeadlineBasis,t.DueAt<=now,
                !c.Authorized || t.OwnerId!=c.PrimaryId || !t.HasScope,t.ServiceId)).ToArray())).ToArray();
        var zone=await db.Agencies.AsNoTracking().Where(a=>a.Id==identity.AgencyId)
            .Select(a=>a.IanaTz).SingleAsync(ct);
        AddAudit(db,identity,"supervision_queue_read","agency",identity.AgencyId,
            Hash(new { knownAt=now,cases=rows }),now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(now,zone,rows);
    }
}
