using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>PreviousId is the document that this one replaces.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PacketFiling(string? Id, string? Kind, string? PreviousId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PacketDecision(string? Decision, string? Reason);

/// <summary>Version is the latest decision that the supervisor saw, and 0 before the first one.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PacketRequirement(string? Id, string? Kind, int? Version, string? ChecklistId, string? Decision, string? Reason);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadPacketAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_packet_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    /// <summary>Stores the file only after the database accepted it, like <see cref="FileDocumentAsync"/>.</summary>
    public Task<string> FilePacketDocumentAsync(RepositoryIdentity identity, string caseId, PacketFiling filing,
        DocumentFile file, Func<CancellationToken, Task> store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filing);
        var previous = OptionalText("previous", filing.PreviousId);
        return DocumentAsync(identity, $"""
            SELECT eisc_packet_file({identity.ActorId},{caseId},{filing.Id ?? ""},{filing.Kind ?? ""},{previous},
                {file.Sha256},{file.LengthBytes},{file.MediaType})::text AS "Value"
            """, ct, (_, token) => store(token));
    }

    public Task<(DocumentFile File, byte[] Bytes)> OpenPacketDocumentAsync(RepositoryIdentity identity, string caseId,
        string documentId, Func<DocumentFile, CancellationToken, Task<byte[]>> fetch, CancellationToken ct = default) =>
        OpenOriginalAsync(identity,
            $"SELECT eisc_packet_open({identity.ActorId},{caseId},{documentId})::text AS \"Value\"", fetch, ct);

    public Task<string> DecidePacketDocumentAsync(RepositoryIdentity identity, string caseId, string documentId,
        PacketDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return DocumentAsync(identity, $"""
            SELECT eisc_packet_decide({identity.ActorId},{caseId},{documentId},{decision.Decision ?? ""},
                {decision.Reason ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> RequirePacketDocumentAsync(RepositoryIdentity identity, string caseId, PacketRequirement body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return DocumentAsync(identity, $"""
            SELECT eisc_packet_require({identity.ActorId},{caseId},{body.Id ?? ""},{body.Kind ?? ""},{body.Version ?? -1},
                {body.ChecklistId ?? ""},{body.Decision ?? ""},{body.Reason ?? ""})::text AS "Value"
            """, ct);
    }
}
