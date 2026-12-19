namespace EI.Data.Records;

// Persistence records are deliberately separate from the immutable
// domain objects. Materializing a database row does not authorize
// a business operation.

public interface IAgencyRow
{
    string AgencyId { get; set; }
    string CreatedBy { get; set; }
    DateTimeOffset CreatedAt { get; set; }
}

public interface IIdentifiedAgencyRow : IAgencyRow
{
    string Id { get; set; }
}

public sealed class AgencyRow : IIdentifiedAgencyRow
{
    public string Id { get; set; } = "";
    public string AgencyId { get; set; } = "";
    public string Name { get; set; } = "";
    public string IanaTz { get; set; } = "";

    // A unique, checked true value limits the install to one agency.
    public bool Singleton { get; set; } = true;

    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PersonRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool VerifiedIdentity { get; set; }
    public string? DisplayName { get; set; }
    public DateOnly? BirthDate { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CaseRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string ChildId { get; set; } = "";
    public string? EiNumber { get; set; }
    public DateOnly ReferralDate { get; set; }
    public string? AssignedCoordinatorId { get; set; }
    public string Status { get; set; } = "";

    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class EventRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string AuthorId { get; set; } = "";
    public string? ParticipantId { get; set; }
    public string Channel { get; set; } = "";

    public DateTimeOffset? StartTs { get; set; }
    public DateTimeOffset? EndTs { get; set; }

    public string ConfirmedFacts { get; set; } = "[]";
    public string? PaponeJson { get; set; }
    public string? SourceBlobId { get; set; }

    public DateTimeOffset BtEffectiveAt { get; set; }
    public DateTimeOffset StKnownAt { get; set; }
    public string? PrevEventId { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class TaskRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public DateTimeOffset DueAt { get; set; }
    public string DeadlineBasis { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ClosingEvidenceEventId { get; set; }
    public string? ServiceId { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
