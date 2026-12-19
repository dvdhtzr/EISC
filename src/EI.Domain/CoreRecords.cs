namespace EI.Domain;

internal static class DomainGuard
{
    internal static string Required(string value, string parameter) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException(
                "A nonblank value is required.", parameter)
            : value;

    internal static string? Optional(string? value, string parameter) =>
        value is null ? null : Required(value, parameter);
}

// Identifiers are opaque. Persistence belongs to M2.
public sealed record RecordStamp
{
    public RecordStamp(
        string agencyId,
        DateTimeOffset createdAt,
        string createdBy)
    {
        AgencyId = DomainGuard.Required(agencyId, nameof(agencyId));
        CreatedAt = createdAt.ToUniversalTime();
        CreatedBy = DomainGuard.Required(createdBy, nameof(createdBy));
    }

    public string AgencyId { get; }
    public DateTimeOffset CreatedAt { get; }
    public string CreatedBy { get; }
}

public sealed record Agency
{
    public Agency(
        string id,
        string name,
        string ianaTimeZone,
        RecordStamp stamp)
    {
        Id = DomainGuard.Required(id, nameof(id));
        Name = DomainGuard.Required(name, nameof(name));
        IanaTimeZone = DomainGuard.Required(
            ianaTimeZone, nameof(ianaTimeZone));
        Stamp = stamp ?? throw new ArgumentNullException(nameof(stamp));

        if (!StringComparer.Ordinal.Equals(Id, Stamp.AgencyId))
            throw new ArgumentException(
                "Agency metadata must identify the same agency.",
                nameof(stamp));
    }

    public string Id { get; }
    public string Name { get; }
    public string IanaTimeZone { get; }
    public RecordStamp Stamp { get; }
}

public sealed record Person
{
    public Person(
        string id,
        string kind,
        bool verifiedIdentity,
        RecordStamp stamp)
    {
        Id = DomainGuard.Required(id, nameof(id));
        Kind = DomainGuard.Required(kind, nameof(kind));
        VerifiedIdentity = verifiedIdentity;
        Stamp = stamp ?? throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string Kind { get; }
    public bool VerifiedIdentity { get; }
    public RecordStamp Stamp { get; }
}

public sealed record CaseRecord
{
    public CaseRecord(
        string id,
        string childId,
        string? eiNumber,
        DateOnly referralDate,
        string? assignedCoordinatorId,
        string status,
        RecordStamp stamp)
    {
        Id = DomainGuard.Required(id, nameof(id));
        ChildId = DomainGuard.Required(childId, nameof(childId));
        EiNumber = DomainGuard.Optional(eiNumber, nameof(eiNumber));
        ReferralDate = referralDate;
        AssignedCoordinatorId = DomainGuard.Optional(
            assignedCoordinatorId, nameof(assignedCoordinatorId));
        Status = DomainGuard.Required(status, nameof(status));
        Stamp = stamp ?? throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string ChildId { get; }
    public string? EiNumber { get; }
    public DateOnly ReferralDate { get; }
    public string? AssignedCoordinatorId { get; }
    public string Status { get; }
    public RecordStamp Stamp { get; }
}

public sealed record ConfirmedFact
{
    public ConfirmedFact(
        string id,
        string text,
        string attributedTo)
    {
        Id = DomainGuard.Required(id, nameof(id));
        Text = DomainGuard.Required(text, nameof(text));
        AttributedTo = DomainGuard.Required(
            attributedTo, nameof(attributedTo));
    }

    public string Id { get; }
    public string Text { get; }
    public string AttributedTo { get; }
}

// Missing or disputed interval endpoints are retained.
// Billing eligibility is evaluated by a separate deterministic rule.
public sealed record CaseEvent
{
    public CaseEvent(
        string id,
        string caseId,
        string kind,
        string authorId,
        string? participantId,
        string channel,
        DateTimeOffset? start,
        DateTimeOffset? end,
        IEnumerable<ConfirmedFact> confirmedFacts,
        string? sourceBlobId,
        DateTimeOffset businessEffectiveAt,
        DateTimeOffset systemKnownAt,
        string? previousEventId,
        RecordStamp stamp,
        PaponeNote? papone = null)
    {
        Id = DomainGuard.Required(id, nameof(id));
        CaseId = DomainGuard.Required(caseId, nameof(caseId));
        Kind = DomainGuard.Required(kind, nameof(kind));
        AuthorId = DomainGuard.Required(authorId, nameof(authorId));
        ParticipantId = DomainGuard.Optional(
            participantId, nameof(participantId));
        Channel = DomainGuard.Required(channel, nameof(channel));

        Start = start?.ToUniversalTime();
        End = end?.ToUniversalTime();

        ArgumentNullException.ThrowIfNull(confirmedFacts);

        var facts = confirmedFacts.ToArray();

        if (facts.Any(fact => fact is null) ||
            facts.Select(fact => fact.Id)
                .Distinct(StringComparer.Ordinal).Count() != facts.Length)
            throw new ArgumentException(
                "Fact identifiers must be unique within an event.",
                nameof(confirmedFacts));

        ConfirmedFacts = Array.AsReadOnly(facts);

        SourceBlobId = DomainGuard.Optional(
            sourceBlobId, nameof(sourceBlobId));

        BusinessEffectiveAt = businessEffectiveAt.ToUniversalTime();
        SystemKnownAt = systemKnownAt.ToUniversalTime();

        PreviousEventId = DomainGuard.Optional(
            previousEventId, nameof(previousEventId));

        if (StringComparer.Ordinal.Equals(Id, PreviousEventId))
            throw new ArgumentException(
                "An event cannot correct itself.",
                nameof(previousEventId));

        Stamp = stamp ?? throw new ArgumentNullException(nameof(stamp));
        Papone = papone;
    }

    [System.Text.Json.Serialization.JsonIgnore(Condition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PaponeNote? Papone { get; }
    public string Id { get; }
    public string CaseId { get; }
    public string Kind { get; }
    public string AuthorId { get; }
    public string? ParticipantId { get; }
    public string Channel { get; }
    public DateTimeOffset? Start { get; }
    public DateTimeOffset? End { get; }
    public IReadOnlyList<ConfirmedFact> ConfirmedFacts { get; }
    public string? SourceBlobId { get; }
    public DateTimeOffset BusinessEffectiveAt { get; }
    public DateTimeOffset SystemKnownAt { get; }
    public string? PreviousEventId { get; }
    public RecordStamp Stamp { get; }
}

public sealed record WorkTask
{
    public WorkTask(
        string id,
        string caseId,
        string kind,
        string ownerId,
        DateTimeOffset dueAt,
        string deadlineBasis,
        string status,
        string? closingEvidenceEventId,
        RecordStamp stamp)
    {
        Id = DomainGuard.Required(id, nameof(id));
        CaseId = DomainGuard.Required(caseId, nameof(caseId));
        Kind = DomainGuard.Required(kind, nameof(kind));
        OwnerId = DomainGuard.Required(ownerId, nameof(ownerId));
        DueAt = dueAt.ToUniversalTime();
        DeadlineBasis = DomainGuard.Required(
            deadlineBasis, nameof(deadlineBasis));
        Status = DomainGuard.Required(status, nameof(status));
        ClosingEvidenceEventId = DomainGuard.Optional(
            closingEvidenceEventId, nameof(closingEvidenceEventId));
        Stamp = stamp ?? throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string CaseId { get; }
    public string Kind { get; }
    public string OwnerId { get; }
    public DateTimeOffset DueAt { get; }
    public string DeadlineBasis { get; }
    public string Status { get; }
    public string? ClosingEvidenceEventId { get; }
    public RecordStamp Stamp { get; }
}

// Immutable in-memory view for rule evaluation.
// This is not a repository or write endpoint.
public sealed class CaseSnapshot
{
    public CaseSnapshot(
        CaseRecord caseRecord,
        IEnumerable<CaseEvent> events)
    {
        Case = caseRecord ??
            throw new ArgumentNullException(nameof(caseRecord));

        ArgumentNullException.ThrowIfNull(events);

        var items = events.ToArray();

        if (items.Any(e =>
            e is null ||
            !StringComparer.Ordinal.Equals(e.CaseId, Case.Id) ||
            !StringComparer.Ordinal.Equals(
                e.Stamp.AgencyId, Case.Stamp.AgencyId)))
            throw new ArgumentException(
                "Events must belong to the same case and agency.",
                nameof(events));

        if (items.Select(e => e.Id)
            .Distinct(StringComparer.Ordinal).Count() != items.Length)
            throw new ArgumentException(
                "Duplicate event identifiers are not allowed.",
                nameof(events));

        Events = Array.AsReadOnly(items);
    }

    public CaseRecord Case { get; }
    public IReadOnlyList<CaseEvent> Events { get; }

    public CaseSnapshot WithEvent(CaseEvent item) =>
        new(Case, Events.Append(item));
}
