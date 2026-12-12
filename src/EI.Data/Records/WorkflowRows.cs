namespace EI.Data.Records;

public sealed class UserAccountRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string PersonId { get; set; } = "";
    public string Username { get; set; } = "";

    // Authentication is not enabled in M2.
    // TOTP material must be an encrypted envelope, never plaintext.
    public string? Argon2Hash { get; set; }
    public string? TotpSecret { get; set; }

    public string[] Roles { get; set; } = Array.Empty<string>();
    public DateTimeOffset? DisabledAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class BlobRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string Hash { get; set; } = "";
    public long LengthBytes { get; set; }
    public string ContentType { get; set; } = "";
    public DateTimeOffset? SupersededAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PlanRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public int Version { get; set; } = 1;
    public DateTimeOffset SignedAt { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string DocumentBlobId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ServiceRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string PlanId { get; set; } = "";
    public int PlanVersion { get; set; } = 1;
    public string Discipline { get; set; } = "";
    public string Frequency { get; set; } = "";
    public int DurationMinutes { get; set; }
    public string Mode { get; set; } = "";
    public string Location { get; set; } = "";

    // An exact authorization version, not a mutable logical reference.
    public string? AuthorizationId { get; set; }
    public int? AuthorizationVersion { get; set; }

    public string Status { get; set; } = "";
    public DateOnly? FirstVisitOn { get; set; }
    public string? FirstVisitEvidenceEventId { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AuthorizationRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string ServiceId { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public int BalanceUnits { get; set; }
    public int Version { get; set; } = 1;
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ConsentRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string ServiceId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string[] Recipients { get; set; } = Array.Empty<string>();
    public string[] Fields { get; set; } = Array.Empty<string>();
    public string Channel { get; set; } = "";
    public string SignerId { get; set; } = "";
    public DateTimeOffset SignedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public int Version { get; set; } = 1;
    public string EvidenceBlobId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AssignmentRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string AgencyUserId { get; set; } = "";
    public string Role { get; set; } = "";
    public string Scope { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset? End { get; set; }
    public string ApproverId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PolicyRuleRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string Jurisdiction { get; set; } = "";
    public string Activity { get; set; } = "";
    public string SourceDocId { get; set; } = "";
    public string Section { get; set; } = "";
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string RuleJson { get; set; } = "{}";
    public int Version { get; set; } = 1;
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class BillingLineRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string ServiceId { get; set; } = "";
    public string AuthorizationId { get; set; } = "";
    public int AuthorizationVersion { get; set; } = 1;
    public DateOnly ServiceDate { get; set; }
    public int ComputedMinutes { get; set; }
    public int CountedMinutes { get; set; }
    public int Units { get; set; }
    public string RateVersion { get; set; } = "";
    public decimal Amount { get; set; }
    public string? SubmissionId { get; set; }
    public string? HoldReason { get; set; }
    public decimal? PaidAmount { get; set; }
    public string? RemittanceId { get; set; }
    public string? PreviousBillingLineId { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AuditEventRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string ActorId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string Action { get; set; } = "";
    public string TargetKind { get; set; } = "";
    public string TargetId { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string RequestHash { get; set; } = "";

    // Populated by a PostgreSQL trigger, not by the caller.
    public long Sequence { get; set; }
    public string? PrevHash { get; set; }
    public string EntryHash { get; set; } = "";

    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
