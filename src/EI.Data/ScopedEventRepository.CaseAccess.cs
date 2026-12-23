using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadCaseAccessAsync(
        RepositoryIdentity identity, string caseId,
        CancellationToken ct = default) =>
        CaseAccessAsync(identity,
            $"SELECT eisc_case_access_read({identity.ActorId},{caseId})::text AS \"Value\"",
            ct);

    public Task<string> GrantCaseAccessAsync(
        RepositoryIdentity identity, string caseId, string id,
        string scope, string accountId, CancellationToken ct = default) =>
        CaseAccessAsync(identity,
            $"SELECT eisc_case_access_grant({identity.ActorId},{caseId},{id},{scope},{accountId})::text AS \"Value\"",
            ct);

    public Task<string> EndCaseAccessAsync(
        RepositoryIdentity identity, string caseId, string assignmentId,
        CancellationToken ct = default) =>
        CaseAccessAsync(identity,
            $"SELECT eisc_case_access_end({identity.ActorId},{caseId},{assignmentId})::text AS \"Value\"",
            ct);

    // The database functions authorize the administrator, bound the scopes and
    // audit each call. The runtime role cannot write an assignment directly.
    private Task<string> CaseAccessAsync(
        RepositoryIdentity identity, FormattableString query,
        CancellationToken ct) => AdministrationAsync(identity, query, ct);

    private async Task<string> AdministrationAsync(
        RepositoryIdentity identity, FormattableString query,
        CancellationToken ct)
    {
        await using var db = Open(identity, "administration");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db, ct);

        try
        {
            var json = await db.Database.SqlQuery<string>(query).SingleAsync(ct);
            await tx.CommitAsync(ct);
            return json;
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            throw new UnauthorizedAccessException("Administration denied.");
        }
        catch (PostgresException error) when (error.SqlState == "22023")
        {
            throw new ArgumentException("Invalid administration request.");
        }
        catch (PostgresException error) when (error.SqlState is "23514" or "23505")
        {
            throw new InvalidOperationException("Administration request conflict.");
        }
    }
}
