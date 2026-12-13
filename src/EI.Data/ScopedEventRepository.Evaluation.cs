using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    public async Task<object> ReadEvaluationAsync(
        RepositoryIdentity identity, string caseId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        await using var db = Open(identity, "evaluation");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db, ct);

        var active = await db.UserAccounts.AsNoTracking().AnyAsync(
            u => u.Id == identity.ActorId && u.DisabledAt == null &&
                 u.Argon2Hash != null && u.TotpSecret != null &&
                 u.Roles.Contains("evaluator"), ct);

        var scopes = await db.Assignments.AsNoTracking()
            .Where(a => a.CaseId == caseId &&
                        a.AgencyUserId == identity.ActorId &&
                        a.Role == "evaluator" && a.Start <= now &&
                        (a.End == null || a.End > now))
            .Select(a => a.Scope).ToArrayAsync(ct);

        if (!active || !scopes.Contains("evaluation"))
            throw new UnauthorizedAccessException("Evaluation access denied.");

        var row = await db.Cases.AsNoTracking()
            .SingleAsync(c => c.Id == caseId, ct);

        var record = new CaseRecord(
            row.Id, row.ChildId, row.EiNumber, row.ReferralDate,
            row.AssignedCoordinatorId, row.Status,
            new RecordStamp(row.AgencyId,row.CreatedAt,row.CreatedBy));

        var owner = row.AssignedCoordinatorId;
        if (string.IsNullOrWhiteSpace(owner))
            throw new InvalidOperationException("Coordinator assignment required.");

        var blobs = await ReadStageEvidenceAsync(
            db,identity,caseId,"signed_health_evidence",now,null,ct);

        var decision = EvaluationRules.EvaluateHealthEvidence(
            record,blobs.Select(b => new HealthEvidence(
                identity.AgencyId,caseId,b,b,true,true)),owner);

        var followups = await db.Tasks.AsNoTracking()
            .Where(t => t.CaseId == caseId &&
                        t.Kind == "obtain_signed_health_evidence")
            .OrderBy(t => t.DueAt)
            .Select(t => new {
                t.Id,t.OwnerId,t.Kind,t.Status,t.DueAt,t.DeadlineBasis
            }).ToArrayAsync(ct);

        var consentAccess = scopes.Contains("consents");
        ConsentHistoryItem[] consents = [];

        if (consentAccess)
        {
            var rows = await db.Set<ConsentRow>().AsNoTracking()
                .Where(c => c.CaseId == caseId && c.CreatedAt <= now)
                .ToListAsync(ct);

            consents = rows.GroupBy(c => c.Id,StringComparer.Ordinal)
                .Select(g => g.MaxBy(c => c.Version)!)
                .Select(c => new ConsentHistoryItem(
                    c.Id,c.Version,c.ServiceId,c.Purpose,c.Recipients,
                    c.Fields,c.Channel,c.SignerId,c.SignedAt,
                    c.RevokedAt,c.EvidenceBlobId)).ToArray();
        }

        var agency = await db.Agencies.AsNoTracking().SingleAsync(ct);

        AddAudit(db,identity,"evaluation_workspace_read","case",
            caseId,Hash(new { caseId, consentAccess }),now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new {
            caseId,knownAt=now,timeZone=agency.IanaTz,
            referralDate=row.ReferralDate,decision,consentAccess,consents,
            verifiedEvidence=blobs.Select(b => new {
                sourceBlobId=b,kind="signed_health_evidence"
            }).ToArray(),
            followups
        };
    }
}
