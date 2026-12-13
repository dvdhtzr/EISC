using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record DraftingAvailability(
    string CaseId,bool AiEnabled,bool DraftAvailable,
    string Reason,DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    public async Task<DraftingAvailability> ReadDraftingAvailabilityAsync(
        RepositoryIdentity identity,string caseId,
        CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db,ct);

        await AuthorizeAsync(db,identity,caseId,now,ct);

        if (!await db.Cases.AsNoTracking().AnyAsync(
            c => c.Id==caseId && c.CreatedAt<=now,ct))
            throw new UnauthorizedAccessException("Case unavailable.");

        AddAudit(db,identity,"drafting_availability_read","case",
            caseId,Hash(new { caseId,aiEnabled=false }),now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new DraftingAvailability(
            caseId,false,false,"ai_disabled",now);
    }
}
