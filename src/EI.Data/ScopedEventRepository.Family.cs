using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;

namespace EI.Data;

/// <summary>A corrected name of the child, as a verified document of the case shows it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NameCorrection(string? Id, string? Name, string? DocumentId, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NameDecision(string? Id, string? Decision, string? Finding);

/// <summary>
/// One entry about the address, the language or a caregiver. Subject names a known caregiver, and
/// Expects the entry that the page showed as current.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FamilyEntry(string? Id, string? Kind, string? Subject, string? Change, string? Expects, DateOnly? ValidFrom,
    string? Source, Dictionary<string, string?>? Details);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadFamilyAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_family_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RecordFamilyAsync(RepositoryIdentity identity, string caseId, FamilyEntry entry,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        // PostgreSQL cannot store this character in JSON.
        if (entry.Details?.Any(x => x.Key.Contains('\0') || x.Value?.Contains('\0') == true) == true)
            throw new ArgumentException("Invalid family details.");
        NpgsqlParameter subject = OptionalText("subject", entry.Subject), expects = OptionalText("expects", entry.Expects),
            from = OptionalDay("from", entry.ValidFrom),
            details = OptionalText("details", entry.Details is null ? null : JsonSerializer.Serialize(entry.Details));
        return DocumentAsync(identity, $"""
            SELECT eisc_family_record({identity.ActorId},{caseId},{entry.Id ?? ""},{entry.Kind ?? ""},{subject},{entry.Change ?? ""},
                {expects},{from},{entry.Source ?? ""},{details})::text AS "Value"
            """, ct);
    }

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
