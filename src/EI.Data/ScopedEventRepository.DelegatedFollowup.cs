using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadDelegatedPrimaryFollowupAsync(RepositoryIdentity identity,string caseId,string reportId,
        CancellationToken ct=default) => ReconcileDelegatedPrimaryFollowupCoreAsync(identity,caseId,reportId,null,null,ct);

    public Task<string> LinkDelegatedPrimaryFollowupAsync(RepositoryIdentity identity,string caseId,string reportId,
        string eventId,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        return DelegatedPrimaryFollowupAsync(identity,caseId,reportId,eventId,ct);
    }

    public Task<string> ReconcileDelegatedPrimaryFollowupAsync(RepositoryIdentity identity,string caseId,string reportId,
        string eventId,string reviewId,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewId);
        return ReconcileDelegatedPrimaryFollowupCoreAsync(identity,caseId,reportId,eventId,reviewId,ct);
    }

    private async Task<string> ReconcileDelegatedPrimaryFollowupCoreAsync(RepositoryIdentity identity,string caseId,
        string reportId,string? eventId,string? reviewId,CancellationToken ct)
    {
        await using var db=Open(identity);
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var ev=new NpgsqlParameter("event",NpgsqlDbType.Text) { Value=(object?)eventId??DBNull.Value };
            var review=new NpgsqlParameter("review",NpgsqlDbType.Text) { Value=(object?)reviewId??DBNull.Value };
            var result=await db.Database.SqlQuery<string>($"""
                SELECT eisc_delegated_followup_reconciliation({caseId},{identity.ActorId},{reportId},{ev},{review})::text AS "Value"
                """).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Delegated provenance reconciliation access denied.");
        }
        catch(PostgresException e) when(e.SqlState is "23514" or "23505")
        {
            throw new InvalidOperationException("Delegated provenance reconciliation is held.");
        }
    }

    private async Task<string> DelegatedPrimaryFollowupAsync(RepositoryIdentity identity,string caseId,string reportId,
        string? eventId,CancellationToken ct)
    {
        await using var db=Open(identity);
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var ev=new NpgsqlParameter("event",NpgsqlDbType.Text) { Value=(object?)eventId??DBNull.Value };
            var result=await db.Database.SqlQuery<string>($"""
                SELECT eisc_delegated_primary_followup({caseId},{identity.ActorId},{reportId},{ev})::text AS "Value"
                """).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Delegated primary followup access denied.");
        }
        catch(PostgresException e) when(e.SqlState is "23514" or "23505")
        {
            throw new InvalidOperationException("Delegated primary followup evidence is held.");
        }
    }
}
