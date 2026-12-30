using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

/// <summary>
/// TargetHash and ReviewVersion name the facts, and DocumentState the document,
/// as the supervisor saw them. The last six members are for a signed contact note.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EvidenceDecision(string? Id, string? Detail, string? TargetHash, int? ReviewVersion,
    string? DocumentId, string? DocumentState, string? Decision, string? Finding,
    DateTimeOffset? OccurredAt, DateTimeOffset? EndedAt,
    string? NoteHash, string? SignerId, DateTimeOffset? SignedAt, string? Receipt, string? PolicyId, int? PolicyVersion);

/// <summary>The name as the document prints it. PersonId is only needed when several people share it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentPerson(string? DocumentId, string? DocumentState, string? Name, string? PersonId);

/// <summary>Who may decide for the child, for one service and purpose. Both days count, and no last day means open-ended.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AuthorityDecision(string? Id, string? ServiceId, string? Purpose, string? TargetHash, int? ReviewVersion,
    string? DocumentId, string? DocumentState, string? Relationship, string? Decision,
    DateOnly? ValidFrom, DateOnly? ValidUntil, string? Finding);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadEvidenceAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_evidence_list({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> ReadEvidenceTargetAsync(RepositoryIdentity identity, string caseId, string area, string subject,
        string? detail, CancellationToken ct = default)
    {
        var part = OptionalText("detail", detail);
        return DocumentAsync(identity,
            $"SELECT eisc_evidence_source({identity.ActorId},{caseId},{area},{subject},{part})::text AS \"Value\"", ct);
    }

    public Task<string> DecideEvidenceAsync(RepositoryIdentity identity, string caseId, string area, string subject,
        EvidenceDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        NpgsqlParameter detail = OptionalText("detail", decision.Detail), note = OptionalText("note", decision.NoteHash),
            signer = OptionalText("signer", decision.SignerId), receipt = OptionalText("receipt", decision.Receipt),
            policy = OptionalText("policy", decision.PolicyId), occurred = OptionalTime("occurred", decision.OccurredAt),
            ended = OptionalTime("ended", decision.EndedAt), signed = OptionalTime("signed", decision.SignedAt),
            version = new("version", NpgsqlDbType.Integer) { Value = (object?)decision.PolicyVersion ?? DBNull.Value };
        return DocumentAsync(identity, $"""
            SELECT eisc_evidence_decide({identity.ActorId},{caseId},{area},{subject},{detail},{decision.Id ?? ""},
                {decision.TargetHash ?? ""},{decision.ReviewVersion ?? -1},{decision.DocumentId ?? ""},{decision.DocumentState ?? ""},
                {decision.Decision ?? ""},{decision.Finding ?? ""},{occurred},{ended},{note},{signer},{signed},{receipt},
                {policy},{version})::text AS "Value"
            """, ct);
    }

    public Task<string> NameDocumentPersonAsync(RepositoryIdentity identity, string caseId, DocumentPerson body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var person = OptionalText("person", body.PersonId);
        return DocumentAsync(identity, $"""
            SELECT eisc_evidence_person({identity.ActorId},{caseId},{body.DocumentId ?? ""},{body.DocumentState ?? ""},
                {body.Name ?? ""},{person})::text AS "Value"
            """, ct);
    }

    public Task<string> ReadAuthorityTargetAsync(RepositoryIdentity identity, string caseId, string person, string service,
        string purpose, CancellationToken ct = default) => DocumentAsync(identity,
            $"SELECT eisc_evidence_authority_source({identity.ActorId},{caseId},{person},{service},{purpose})::text AS \"Value\"", ct);

    public Task<string> DecideAuthorityAsync(RepositoryIdentity identity, string caseId, string person, AuthorityDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        NpgsqlParameter from = OptionalDay("from", decision.ValidFrom), until = OptionalDay("until", decision.ValidUntil);
        return DocumentAsync(identity, $"""
            SELECT eisc_evidence_authority_decide({identity.ActorId},{caseId},{person},{decision.ServiceId ?? ""},{decision.Purpose ?? ""},
                {decision.Id ?? ""},{decision.TargetHash ?? ""},{decision.ReviewVersion ?? -1},{decision.DocumentId ?? ""},
                {decision.DocumentState ?? ""},{decision.Relationship ?? ""},{decision.Decision ?? ""},{from},{until},
                {decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }

    private static NpgsqlParameter OptionalTime(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = (object?)value?.ToUniversalTime() ?? DBNull.Value };
}
