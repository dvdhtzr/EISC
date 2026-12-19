using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    public async Task<string> ReadTemporaryCoverageAsync(RepositoryIdentity identity,
        string caseId,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        await using var db=Open(identity);
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var result=await db.Database.SqlQuery<string>($"""
                SELECT eisc_read_temporary_coverage({caseId},{identity.ActorId})::text AS "Value"
                """).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Temporary coverage access denied.");
        }
    }
}
