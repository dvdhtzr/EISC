using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Rules;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

/// <summary>
/// A new version of the rule RuleId, or a new rule when that ID is unused.
/// Basis says whether the value is invented or approved by the agency.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PolicyValueProposal(string? Id, string? RuleId, string? Activity, string? Source, string? Section,
    DateOnly? EffectiveFrom, DateOnly? EffectiveTo, string? Basis, JsonElement Value);

public sealed partial class ScopedEventRepository
{
    private static readonly string[] PolicyConflicts =
    [
        "policy_request_reused", "policy_rule_id_used", "policy_value_changed",
        "policy_period_overlaps", "policy_proposal_decided"
    ];

    public Task<string> ReadPolicyValuesAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        PolicyAsync(identity, $"SELECT eisc_policy_list({identity.ActorId})::text AS \"Value\"", ct);

    public Task<string> ProposePolicyValueAsync(RepositoryIdentity identity, PolicyValueProposal proposal,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var value = PolicyValueRules.Normalize(proposal.Activity ?? "", proposal.Value);
        NpgsqlParameter Day(string name, DateOnly? day) =>
            new(name, NpgsqlDbType.Date) { Value = (object?)day ?? DBNull.Value };
        NpgsqlParameter from = Day("from", proposal.EffectiveFrom), to = Day("to", proposal.EffectiveTo);
        return PolicyAsync(identity, $"""
            SELECT eisc_policy_propose({identity.ActorId},{proposal.Id ?? ""},{proposal.RuleId ?? ""},{proposal.Activity},
                {proposal.Source ?? ""},{proposal.Section ?? ""},{from},{to},{proposal.Basis ?? ""},
                CAST({value} AS jsonb))::text AS "Value"
            """, ct);
    }

    public Task<string> DecidePolicyValueAsync(RepositoryIdentity identity, string proposalId, string decision,
        string reason, CancellationToken ct = default) =>
        PolicyAsync(identity,
            $"SELECT eisc_policy_decide({identity.ActorId},{proposalId},{decision},{reason})::text AS \"Value\"", ct);

    // The database functions check the actor, compare people and audit each change.
    private async Task<string> PolicyAsync(RepositoryIdentity identity, FormattableString query, CancellationToken ct)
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
            throw new UnauthorizedAccessException("Policy value access denied.");
        }
        catch (PostgresException e) when (e.SqlState == "22023")
        {
            throw new ArgumentException("Invalid policy value request.");
        }
        catch (PostgresException e) when (e.SqlState == "23514" && PolicyConflicts.Contains(e.MessageText))
        {
            throw new OperationConflictException(e.MessageText, "Policy value refused.");
        }
    }
}
