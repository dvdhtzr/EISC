using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private static readonly string[] BillingAuthorityConflicts =
    [
        "billing_authority_reused", "billing_authority_ended", "billing_authority_end_outside", "billing_entity_overlaps",
        "provider_number_overlaps"
    ];

    /// <summary>Who may bill for the agency. Administrators and supervisors read it.</summary>
    public Task<string> ReadBillingAuthorityAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        BillingAuthorityAsync(identity, $"SELECT eisc_billing_authority_list({identity.ActorId})::text AS \"Value\"", ct);

    /// <summary>A new record of who may bill. Only an administrator records one.</summary>
    public Task<string> RecordBillingAuthorityAsync(RepositoryIdentity identity, JsonElement body,
        CancellationToken ct = default) =>
        BillingAuthorityAsync(identity,
            $"SELECT eisc_billing_authority_record({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    private static readonly string[] FilingReliefConflicts =
    [
        "filing_relief_reused", "filing_relief_submitted", "filing_limit_unknown", "filing_relief_recorded"
    ];

    /// <summary>Relief from the filing limit of one line, recorded by its biller.</summary>
    public Task<string> RecordFilingReliefAsync(RepositoryIdentity identity, JsonElement body,
        CancellationToken ct = default) =>
        BillingAuthorityAsync(identity,
            $"SELECT eisc_billing_filing_relief_record({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"",
            ct, FilingReliefConflicts);

    private static readonly string[] PayerOutcomeConflicts =
    [
        "payer_outcome_reused", "payer_outcome_not_received", "payer_outcome_corrected",
        "payer_outcome_nothing_to_correct", "payer_outcome_needs_correction"
    ];

    /// <summary>The payer's decision on the latest received delivery of a line, or its correction.</summary>
    public Task<string> RecordPayerOutcomeAsync(RepositoryIdentity identity, JsonElement body,
        CancellationToken ct = default) =>
        BillingAuthorityAsync(identity,
            $"SELECT eisc_billing_payer_outcome_record({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"",
            ct, PayerOutcomeConflicts);

    private static readonly string[] DepositConflicts =
    [
        "deposit_reused", "deposit_reference_used", "deposit_match_reused", "deposit_matched",
        "deposit_route_differs", "deposit_remittance_matched"
    ];

    /// <summary>The deposits, and the confirmed remittances of the biller's cases that no deposit holds.</summary>
    public Task<string> ReadDepositsAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        BillingAuthorityAsync(identity, $"SELECT eisc_billing_deposit_list({identity.ActorId})::text AS \"Value\"", ct,
            DepositConflicts);

    /// <summary>A bank deposit, or the remittances it holds. Only a biller records them.</summary>
    public Task<string> RecordDepositAsync(RepositoryIdentity identity, JsonElement body,
        CancellationToken ct = default) =>
        BillingAuthorityAsync(identity,
            $"SELECT eisc_billing_deposit_record({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"",
            ct, DepositConflicts);

    // The database functions check the actor and its role, and audit each record.
    private async Task<string> BillingAuthorityAsync(RepositoryIdentity identity, FormattableString query,
        CancellationToken ct, string[]? conflicts = null)
    {
        conflicts ??= BillingAuthorityConflicts;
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
            throw new UnauthorizedAccessException("Billing access denied.");
        }
        catch (PostgresException e) when (e.SqlState == "22023")
        {
            throw new ArgumentException("Invalid billing record.");
        }
        catch (PostgresException e) when (e.SqlState == "23514" && conflicts.Contains(e.MessageText))
        {
            throw new OperationConflictException(e.MessageText, "Billing record refused.");
        }
    }
}
