using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

public sealed record DelegatedWorkCommand(string CaseId,string ProposalId,string TaskId,string RequestId,
    string Activity,DateTimeOffset OccurredAt,string Summary,string NextAction,DateTimeOffset? RetryAt,string? ParticipantId);

public sealed record DelegatedHandoffCommand(string CaseId,string ReportId,string Decision,string Finding);

public sealed partial class ScopedEventRepository
{
    public async Task<string> RecordDelegatedWorkAsync(RepositoryIdentity identity,DelegatedWorkCommand command,
        CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await using var db=Open(identity);
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var retry=new NpgsqlParameter("retry",NpgsqlDbType.TimestampTz)
                { Value=(object?)command.RetryAt?.ToUniversalTime()??DBNull.Value };
            var participant=new NpgsqlParameter("participant",NpgsqlDbType.Text)
                { Value=(object?)command.ParticipantId??DBNull.Value };
            var result=await db.Database.SqlQuery<string>($"""
                SELECT eisc_record_delegated_work({command.CaseId},{identity.ActorId},{command.ProposalId},
                    {command.TaskId},{command.RequestId},{command.Activity},{command.OccurredAt.ToUniversalTime()},
                    {command.Summary},{command.NextAction},{retry},
                    {participant})::text AS "Value"
                """).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Delegated work access denied.");
        }
        catch(PostgresException e) when(e.SqlState=="22023")
        {
            throw new ArgumentException("Invalid delegated work report.");
        }
        catch(PostgresException e) when(e.SqlState=="23505")
        {
            throw new InvalidOperationException("Conflicting delegated work report.");
        }
    }

    public async Task<string> ReadDelegatedPrimaryInboxAsync(RepositoryIdentity identity,string caseId,
        string? after,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        if (after is not null && (after.Length!=32 ||
            after.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))))
            throw new ArgumentException("Invalid report cursor.");
        await using var db=Open(identity);
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var cursor=new NpgsqlParameter("cursor",NpgsqlDbType.Text) {Value=(object?)after??DBNull.Value};
            var result=await db.Database.SqlQuery<string>($"""
                SELECT eisc_delegated_primary_inbox({caseId},{identity.ActorId},{cursor})::text AS "Value"
                """).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Delegated primary inbox access denied.");
        }
    }

    public Task<string> ReadDelegatedWorkHandoffAsync(RepositoryIdentity identity,string caseId,string reportId,
        CancellationToken ct=default) => DelegatedHandoffAsync(identity,caseId,reportId,null,null,ct);

    public Task<string> RecordDelegatedWorkHandoffAsync(RepositoryIdentity identity,DelegatedHandoffCommand command,
        CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Decision is not ("received_for_followup" or "needs_correction"))
            throw new ArgumentException("Explicit nonclinical handoff disposition required.");
        return DelegatedHandoffAsync(identity,command.CaseId,command.ReportId,command.Decision,command.Finding,ct);
    }

    private async Task<string> DelegatedHandoffAsync(RepositoryIdentity identity,string caseId,string reportId,
        string? decision,string? finding,CancellationToken ct)
    {
        await using var db=Open(identity);
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var decisionParameter=new NpgsqlParameter("decision",NpgsqlDbType.Text)
                { Value=(object?)decision??DBNull.Value };
            var findingParameter=new NpgsqlParameter("finding",NpgsqlDbType.Text)
                { Value=(object?)finding??DBNull.Value };
            var result=await db.Database.SqlQuery<string>($"""
                SELECT eisc_delegated_work_handoff({caseId},{identity.ActorId},{reportId},
                    {decisionParameter},{findingParameter})::text AS "Value"
                """).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Delegated handoff access denied.");
        }
        catch(PostgresException e) when(e.SqlState=="22023")
        {
            throw new ArgumentException("Invalid delegated work disposition.");
        }
        catch(PostgresException e) when(e.SqlState=="23505")
        {
            throw new InvalidOperationException("Conflicting delegated work disposition.");
        }
    }
}
