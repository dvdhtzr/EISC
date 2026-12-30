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

    private static NpgsqlParameter OptionalTime(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = (object?)value?.ToUniversalTime() ?? DBNull.Value };
}
