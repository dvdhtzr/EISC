using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private static readonly string[] BillingAuthorityConflicts =
    [
        "billing_authority_reused", "billing_authority_ended", "billing_authority_end_outside", "billing_entity_overlaps"
    ];

    /// <summary>Who may bill for the agency. Administrators and supervisors read it.</summary>
    public Task<string> ReadBillingAuthorityAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        BillingAuthorityAsync(identity, $"SELECT eisc_billing_authority_list({identity.ActorId})::text AS \"Value\"", ct);

    /// <summary>A new record of who may bill. Only an administrator records one.</summary>
    public Task<string> RecordBillingAuthorityAsync(RepositoryIdentity identity, JsonElement body,
        CancellationToken ct = default) =>
        BillingAuthorityAsync(identity,
            $"SELECT eisc_billing_authority_record({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    // The database functions check the actor and its role, and audit each record.
    private async Task<string> BillingAuthorityAsync(RepositoryIdentity identity, FormattableString query,
        CancellationToken ct)
    {
        await using var db = Open(identity, identity.Purpose);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db, ct);
        try
        {
            var json = await db.Database.SqlQuery<string>(query).SingleAsync(ct);
            await tx.CommitAsync(ct);
            return json;
        }
        catch (PostgresException e) when (e.SqlState == "42501")
        {
            throw new UnauthorizedAccessException("Billing authority access denied.");
        }
        catch (PostgresException e) when (e.SqlState == "22023")
        {
            throw new ArgumentException("Invalid billing authority.");
        }
        catch (PostgresException e) when (e.SqlState == "23514" && BillingAuthorityConflicts.Contains(e.MessageText))
        {
            throw new OperationConflictException(e.MessageText, "Billing authority refused.");
        }
    }
}
