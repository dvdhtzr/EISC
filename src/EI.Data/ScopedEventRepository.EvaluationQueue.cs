using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    public async Task<object> ReadEvaluationQueueAsync(
        RepositoryIdentity identity,CancellationToken ct = default)
    {
        await using var db = Open(identity,"evaluation");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db,ct);

        var active = await db.UserAccounts.AsNoTracking().AnyAsync(
            u => u.Id == identity.ActorId && u.DisabledAt == null &&
                 u.Argon2Hash != null && u.TotpSecret != null &&
                 u.Roles.Contains("evaluator"),ct);

        if (!active)
            throw new UnauthorizedAccessException("Evaluation access denied.");

        var cases = await db.Cases.AsNoTracking()
            .Where(c => c.CreatedAt <= now &&
                db.Assignments.Any(a =>
                    a.CaseId == c.Id &&
                    a.AgencyUserId == identity.ActorId &&
                    a.Role == "evaluator" &&
                    a.Scope == "evaluation" &&
                    a.Start <= now &&
                    (a.End == null || a.End > now)))
            .OrderBy(c => c.ReferralDate)
            .ThenBy(c => c.Id)
            .Select(c => new {
                caseId=c.Id,
                referralDate=c.ReferralDate,
                status=c.Status
            }).ToArrayAsync(ct);

        var rows = new List<object>();
        foreach (var item in cases)
        {
            var projection = item.status=="open"
                ? await ReadEvaluationProjectionAsync(db,identity,item.caseId,now,ct)
                : null;

            rows.Add(new {
                item.caseId,item.referralDate,item.status,
                packetDue=projection?.PacketDue,
                packetOverdue=projection?.PacketOverdue ?? false,
                followupOwnerId=projection?.FollowupOwnerId,
                holds=projection?.Holds ?? []
            });
        }

        AddAudit(db,identity,"evaluation_queue_read","agency",
            identity.AgencyId,Hash(new { operation="evaluation_queue" }),now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new { cases=rows,knownAt=now };
    }
}
