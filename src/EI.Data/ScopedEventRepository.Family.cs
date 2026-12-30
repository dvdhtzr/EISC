using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>A corrected name of the child, as a verified document of the case shows it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NameCorrection(string? Id, string? Name, string? DocumentId, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NameDecision(string? Id, string? Decision, string? Finding);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadFamilyAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_family_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> ProposeNameAsync(RepositoryIdentity identity, string caseId, NameCorrection correction,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(correction);
        return DocumentAsync(identity, $"""
            SELECT eisc_family_name_propose({identity.ActorId},{caseId},{correction.Id ?? ""},{correction.Name ?? ""},
                {correction.DocumentId ?? ""},{correction.Reason ?? ""})::text AS "Value"
            """, ct);
    }

    /// <summary>An approval changes the name, and opens the change form, in the same transaction.</summary>
    public Task<string> DecideNameAsync(RepositoryIdentity identity, string caseId, string correctionId, NameDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return DocumentAsync(identity, $"""
            SELECT eisc_family_name_decide({identity.ActorId},{caseId},{correctionId},{decision.Id ?? ""},
                {decision.Decision ?? ""},{decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }
}
