using System.Text.Json;
using EI.Data.Records;
using EI.Domain;

namespace EI.Data;

public static class EventMapping
{
    private sealed record Fact(
        string Id,
        string Text,
        string AttributedTo);

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public static EventRow ToRow(CaseEvent value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var facts = value.ConfirmedFacts
            .Select(f => new Fact(
                f.Id, f.Text, f.AttributedTo))
            .ToArray();

        return new EventRow
        {
            AgencyId = value.Stamp.AgencyId,
            Id = value.Id,
            CaseId = value.CaseId,
            Kind = value.Kind,
            AuthorId = value.AuthorId,
            ParticipantId = value.ParticipantId,
            Channel = value.Channel,
            StartTs = value.Start,
            EndTs = value.End,
            ConfirmedFacts = JsonSerializer.Serialize(
                facts, JsonOptions),
            PaponeJson = value.Papone is null ? null :
                JsonSerializer.Serialize(value.Papone, JsonOptions),
            SourceBlobId = value.SourceBlobId,
            BtEffectiveAt = value.BusinessEffectiveAt,
            StKnownAt = value.SystemKnownAt,
            PrevEventId = value.PreviousEventId,
            CreatedAt = value.Stamp.CreatedAt,
            CreatedBy = value.Stamp.CreatedBy
        };
    }

    public static CaseEvent ToDomain(EventRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var facts = JsonSerializer.Deserialize<Fact[]>(
            row.ConfirmedFacts, JsonOptions)
            ?? throw new InvalidOperationException(
                "Persisted event facts are invalid.");

        return new CaseEvent(
            row.Id,
            row.CaseId,
            row.Kind,
            row.AuthorId,
            row.ParticipantId,
            row.Channel,
            row.StartTs,
            row.EndTs,
            facts.Select(f => new ConfirmedFact(
                f.Id, f.Text, f.AttributedTo)),
            row.SourceBlobId,
            row.BtEffectiveAt,
            row.StKnownAt,
            row.PrevEventId,
            new RecordStamp(
                row.AgencyId,
                row.CreatedAt,
                row.CreatedBy),
            row.PaponeJson is null ? null :
                JsonSerializer.Deserialize<PaponeNote>(row.PaponeJson, JsonOptions)
                    ?? throw new InvalidOperationException("Invalid PAPONE record."));
    }
}
