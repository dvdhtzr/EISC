using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

/// <summary>What the referral document says, as somebody typed it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReferralEntry(string? Id, string? ChildName, DateOnly? BirthDate, string? EiNumber, DateOnly? ReferralDate);

/// <summary>
/// State is the referral and its matches as the supervisor saw them. SameChildId names a known
/// child, and DifferentChildIds the children with the same name and birth date who are not this one.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReferralDecision(string? Id, string? State, string? Decision, string? CoordinatorId,
    string? SameChildId, string[]? DifferentChildIds, string? Finding);

public sealed partial class ScopedEventRepository
{
    private const string ApplicablePolicyRequired = "Exactly one applicable policy identity required.";

    public Task<string> ReadReferralsAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_referral_entry_list({identity.ActorId})::text AS \"Value\"", ct);

    /// <summary>The store action runs after the database accepted the referral and before that is final.</summary>
    public Task<string> EnterReferralAsync(RepositoryIdentity identity, ReferralEntry entry, DocumentFile file,
        Func<CancellationToken, Task> store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        NpgsqlParameter born = OptionalDay("born", entry.BirthDate), referred = OptionalDay("referred", entry.ReferralDate);
        return DocumentAsync(identity, $"""
            SELECT eisc_referral_entry_add({identity.ActorId},{entry.Id ?? ""},{entry.ChildName ?? ""},{born},{entry.EiNumber ?? ""},
                {referred},{file.Sha256},{file.LengthBytes},{file.MediaType})::text AS "Value"
            """, ct, (_, token) => store(token));
    }

    /// <summary>Records the opening only when the fetch action returned the stored file.</summary>
    public Task<(DocumentFile File, byte[] Bytes)> OpenReferralAsync(RepositoryIdentity identity, string entryId,
        Func<DocumentFile, CancellationToken, Task<byte[]>> fetch, CancellationToken ct = default) =>
        OpenOriginalAsync(identity, $"SELECT eisc_referral_entry_open({identity.ActorId},{entryId})::text AS \"Value\"", fetch, ct);

    public Task<string> DecideReferralAsync(RepositoryIdentity identity, string entryId, ReferralDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        NpgsqlParameter coordinator = OptionalText("coordinator", decision.CoordinatorId), same = OptionalText("same", decision.SameChildId),
            different = new("different", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = decision.DifferentChildIds ?? [] };
        return DocumentAsync(identity, $"""
            SELECT eisc_referral_entry_decide({identity.ActorId},{entryId},{decision.Id ?? ""},{decision.State ?? ""},
                {decision.Decision ?? ""},{coordinator},{same},{different},{decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }

    /// <summary>
    /// The referral itself identifies the request, so a repeated admission returns the first one.
    /// </summary>
    public async Task<string> AdmitEnteredReferralAsync(RepositoryIdentity identity, string entryId, CancellationToken ct = default)
    {
        var evidence = await DocumentAsync(identity,
            $"SELECT eisc_referral_entry_evidence({identity.ActorId},{entryId}) AS \"Value\"", ct);
        try
        {
            await AdmitReferralAsync(identity, new(evidence, "referral-entry:" + evidence, "0"), ct);
        }
        catch (InvalidOperationException e) when (e.Message is ApplicablePolicyRequired or ReferralPolicyMismatch)
        {
            throw new OperationConflictException("referral_policy_missing", e.Message);
        }
        catch (InvalidOperationException e) when (e.GetType() == typeof(InvalidOperationException))
        {
            throw new OperationConflictException("referral_changed", e.Message);
        }
        return await ReadReferralsAsync(identity, ct);
    }
}
