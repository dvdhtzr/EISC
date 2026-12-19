namespace EI.Domain;

// These are manually reported narrative sections, not findings,
// authorization, proof of delivery or a signature.
public sealed record PaponeContent(
    string? Purpose, string? Action, string? ParticipantResponse,
    string? Outcome, string? NextSteps, string? Evidence,
    string? ParticipantId, string? ContactRecipientId,
    string? EvidenceEventId)
{
    public void Validate()
    {
        foreach (var text in new[] { Purpose, Action, ParticipantResponse,
                     Outcome, NextSteps, Evidence })
            if (text is not null &&
                (string.IsNullOrWhiteSpace(text) || text.Length > 4000))
                throw new ArgumentException("Invalid PAPONE section.");

        foreach (var id in new[] { ParticipantId, ContactRecipientId,
                     EvidenceEventId })
            if (id is not null &&
                (string.IsNullOrWhiteSpace(id) || id.Length > 200 ||
                 id.Any(char.IsControl)))
                throw new ArgumentException("Invalid PAPONE reference.");

        if (ParticipantResponse is not null && ParticipantId is null)
            throw new ArgumentException("An actual response needs a participant.");
    }
}

// Immutable snapshot of server-resolved identity and task metadata.
// Saving a note is not an authorized signing operation.
public sealed record PaponeNote(
    PaponeContent Content,
    string ServiceRecipientId, string? ServiceRecipientName,
    string? ParticipantName, string? ContactRecipientName,
    string? AuthorName, string AuthorTitle,
    string? CommitmentFactId, DateTimeOffset? CommitmentDueAt)
{
    public string SignatureStatus => "unsigned";
    public DateTimeOffset? SignedAt => null;
}
