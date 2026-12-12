namespace EI.Domain;

public sealed record DateWindow
{
    public DateWindow(DateOnly start, DateOnly end)
    {
        if (end < start)
            throw new ArgumentException("Invalid date window.");

        Start = start;
        End = end;
    }

    public DateOnly Start { get; }
    public DateOnly End { get; }

    public bool Contains(DateOnly day) =>
        day >= Start && day <= End;
}

public sealed record PolicyRule
{
    public PolicyRule(
        string id,
        string jurisdiction,
        string activity,
        string sourceDocumentId,
        string section,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo,
        string ruleJson,
        int version,
        RecordStamp stamp)
    {
        if (version < 1)
            throw new ArgumentOutOfRangeException(nameof(version));

        if (effectiveTo is { } end && end < effectiveFrom)
            throw new ArgumentException("Invalid policy period.");

        Id = DomainGuard.Required(id, nameof(id));
        Jurisdiction = DomainGuard.Required(
            jurisdiction, nameof(jurisdiction));
        Activity = DomainGuard.Required(activity, nameof(activity));
        SourceDocumentId = DomainGuard.Required(
            sourceDocumentId, nameof(sourceDocumentId));
        Section = DomainGuard.Required(section, nameof(section));
        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;

        RuleJson = DomainGuard.Required(ruleJson, nameof(ruleJson));

        using var document =
            System.Text.Json.JsonDocument.Parse(RuleJson);

        if (document.RootElement.ValueKind !=
            System.Text.Json.JsonValueKind.Object)
            throw new ArgumentException(
                "Policy JSON must be an object.", nameof(ruleJson));

        Version = version;
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string Jurisdiction { get; }
    public string Activity { get; }
    public string SourceDocumentId { get; }
    public string Section { get; }
    public DateOnly EffectiveFrom { get; }
    public DateOnly? EffectiveTo { get; }
    public string RuleJson { get; }
    public int Version { get; }
    public RecordStamp Stamp { get; }

    public bool AppliesOn(DateOnly date) =>
        date >= EffectiveFrom &&
        (EffectiveTo is null || date <= EffectiveTo.Value);
}

public sealed record ConsentRecord
{
    public ConsentRecord(
        string id,
        string caseId,
        string serviceId,
        string purpose,
        IEnumerable<string> recipients,
        IEnumerable<string> fields,
        string channel,
        string signerId,
        DateTimeOffset signedAt,
        DateTimeOffset? revokedAt,
        int version,
        string evidenceBlobId,
        RecordStamp stamp)
    {
        if (version < 1)
            throw new ArgumentOutOfRangeException(nameof(version));

        if (revokedAt is { } revoked && revoked < signedAt)
            throw new ArgumentException("Revocation precedes signing.");

        Id = DomainGuard.Required(id, nameof(id));
        CaseId = DomainGuard.Required(caseId, nameof(caseId));
        ServiceId = DomainGuard.Required(serviceId, nameof(serviceId));
        Purpose = DomainGuard.Required(purpose, nameof(purpose));
        Recipients = FreezeScope(recipients, nameof(recipients));
        Fields = FreezeScope(fields, nameof(fields));
        Channel = DomainGuard.Required(channel, nameof(channel));
        SignerId = DomainGuard.Required(signerId, nameof(signerId));
        SignedAt = signedAt.ToUniversalTime();
        RevokedAt = revokedAt?.ToUniversalTime();
        Version = version;
        EvidenceBlobId = DomainGuard.Required(
            evidenceBlobId, nameof(evidenceBlobId));
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    private static IReadOnlyList<string> FreezeScope(
        IEnumerable<string> values,
        string parameter)
    {
        ArgumentNullException.ThrowIfNull(values);

        var items = values.Select(
            v => DomainGuard.Required(v, parameter))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (items.Length == 0)
            throw new ArgumentException(
                "Explicit nonempty scope required.", parameter);

        return Array.AsReadOnly(items);
    }

    public string Id { get; }
    public string CaseId { get; }
    public string ServiceId { get; }
    public string Purpose { get; }
    public IReadOnlyList<string> Recipients { get; }
    public IReadOnlyList<string> Fields { get; }
    public string Channel { get; }
    public string SignerId { get; }
    public DateTimeOffset SignedAt { get; }
    public DateTimeOffset? RevokedAt { get; }
    public int Version { get; }
    public string EvidenceBlobId { get; }
    public RecordStamp Stamp { get; }
}

public sealed record PlanRecord
{
    public PlanRecord(
        string id,
        string caseId,
        int version,
        DateTimeOffset signedAt,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo,
        string documentBlobId,
        RecordStamp stamp)
    {
        if (version < 1)
            throw new ArgumentOutOfRangeException(nameof(version));

        if (effectiveTo is { } end && end < effectiveFrom)
            throw new ArgumentException("Invalid plan period.");

        Id = DomainGuard.Required(id, nameof(id));
        CaseId = DomainGuard.Required(caseId, nameof(caseId));
        Version = version;
        SignedAt = signedAt.ToUniversalTime();
        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;
        DocumentBlobId = DomainGuard.Required(
            documentBlobId, nameof(documentBlobId));
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string CaseId { get; }
    public int Version { get; }
    public DateTimeOffset SignedAt { get; }
    public DateOnly EffectiveFrom { get; }
    public DateOnly? EffectiveTo { get; }
    public string DocumentBlobId { get; }
    public RecordStamp Stamp { get; }
}

public sealed record ServiceRecord
{
    public ServiceRecord(
        string id,
        string planId,
        string discipline,
        string frequency,
        int durationMinutes,
        string mode,
        string location,
        string authorizationId,
        RecordStamp stamp)
    {
        if (durationMinutes <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(durationMinutes));

        Id = DomainGuard.Required(id, nameof(id));
        PlanId = DomainGuard.Required(planId, nameof(planId));
        Discipline = DomainGuard.Required(
            discipline, nameof(discipline));
        Frequency = DomainGuard.Required(
            frequency, nameof(frequency));
        DurationMinutes = durationMinutes;
        Mode = DomainGuard.Required(mode, nameof(mode));
        Location = DomainGuard.Required(location, nameof(location));
        AuthorizationId = DomainGuard.Required(
            authorizationId, nameof(authorizationId));
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string PlanId { get; }
    public string Discipline { get; }
    public string Frequency { get; }
    public int DurationMinutes { get; }
    public string Mode { get; }
    public string Location { get; }
    public string AuthorizationId { get; }
    public RecordStamp Stamp { get; }
}

public sealed record AuthorizationRecord
{
    public AuthorizationRecord(
        string id,
        string serviceId,
        DateWindow period,
        int balanceUnits,
        int version,
        RecordStamp stamp)
    {
        if (balanceUnits < 0)
            throw new ArgumentOutOfRangeException(nameof(balanceUnits));

        if (version < 1)
            throw new ArgumentOutOfRangeException(nameof(version));

        Id = DomainGuard.Required(id, nameof(id));
        ServiceId = DomainGuard.Required(serviceId, nameof(serviceId));
        Period = period ??
            throw new ArgumentNullException(nameof(period));
        BalanceUnits = balanceUnits;
        Version = version;
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string ServiceId { get; }
    public DateWindow Period { get; }
    public int BalanceUnits { get; }
    public int Version { get; }
    public RecordStamp Stamp { get; }
}

public sealed record AssignmentRecord
{
    public AssignmentRecord(
        string id,
        string caseId,
        string agencyUserId,
        string role,
        string scope,
        DateTimeOffset start,
        DateTimeOffset? end,
        string approverId,
        RecordStamp stamp)
    {
        if (end is { } finish && finish < start)
            throw new ArgumentException("Invalid assignment period.");

        Id = DomainGuard.Required(id, nameof(id));
        CaseId = DomainGuard.Required(caseId, nameof(caseId));
        AgencyUserId = DomainGuard.Required(
            agencyUserId, nameof(agencyUserId));
        Role = DomainGuard.Required(role, nameof(role));
        Scope = DomainGuard.Required(scope, nameof(scope));
        Start = start.ToUniversalTime();
        End = end?.ToUniversalTime();
        ApproverId = DomainGuard.Required(
            approverId, nameof(approverId));
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string CaseId { get; }
    public string AgencyUserId { get; }
    public string Role { get; }
    public string Scope { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset? End { get; }
    public string ApproverId { get; }
    public RecordStamp Stamp { get; }
}

// These records represent domain facts, not authentication,
// payment, submission, or persistence implementations.

public sealed class UserAccountRecord
{
    public UserAccountRecord(
        string id,
        string personId,
        string username,
        string argon2Hash,
        string totpSecret,
        IEnumerable<string> roles,
        DateTimeOffset? disabledAt,
        RecordStamp stamp)
    {
        Id = DomainGuard.Required(id, nameof(id));
        PersonId = DomainGuard.Required(personId, nameof(personId));
        Username = DomainGuard.Required(username, nameof(username));
        Argon2Hash = DomainGuard.Required(
            argon2Hash, nameof(argon2Hash));
        TotpSecret = DomainGuard.Required(
            totpSecret, nameof(totpSecret));

        ArgumentNullException.ThrowIfNull(roles);

        var values = roles.Select(
            r => DomainGuard.Required(r, nameof(roles)))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Roles = Array.AsReadOnly(values);
        DisabledAt = disabledAt?.ToUniversalTime();
        Stamp = stamp ??
            throw new ArgumentNullException(nameof(stamp));
    }

    public string Id { get; }
    public string PersonId { get; }
    public string Username { get; }
    public string Argon2Hash { get; }
    public string TotpSecret { get; }
    public IReadOnlyList<string> Roles { get; }
    public DateTimeOffset? DisabledAt { get; }
    public RecordStamp Stamp { get; }
}

public sealed record BillingLineRecord(
    string Id,
    string CaseId,
    string ServiceId,
    string AuthorizationId,
    DateOnly ServiceDate,
    int ComputedMinutes,
    int CountedMinutes,
    int Units,
    string RateVersion,
    decimal Amount,
    string? SubmissionId,
    string? HoldReason,
    decimal? PaidAmount,
    string? RemittanceId,
    RecordStamp Stamp)
{
    public string Id { get; } =
        DomainGuard.Required(Id, nameof(Id));

    public string CaseId { get; } =
        DomainGuard.Required(CaseId, nameof(CaseId));

    public string ServiceId { get; } =
        DomainGuard.Required(ServiceId, nameof(ServiceId));

    public string AuthorizationId { get; } =
        DomainGuard.Required(
            AuthorizationId, nameof(AuthorizationId));

    public DateOnly ServiceDate { get; } = ServiceDate;

    public int ComputedMinutes { get; } =
        NonNegative(ComputedMinutes, nameof(ComputedMinutes));

    public int CountedMinutes { get; } =
        NonNegative(CountedMinutes, nameof(CountedMinutes));

    public int Units { get; } =
        NonNegative(Units, nameof(Units));

    public string RateVersion { get; } =
        DomainGuard.Required(RateVersion, nameof(RateVersion));

    // Monetary eligibility and correction semantics belong to M3.
    public decimal Amount { get; } = Amount;

    public string? SubmissionId { get; } =
        DomainGuard.Optional(SubmissionId, nameof(SubmissionId));

    public string? HoldReason { get; } =
        DomainGuard.Optional(HoldReason, nameof(HoldReason));

    public decimal? PaidAmount { get; } = PaidAmount;

    public string? RemittanceId { get; } =
        DomainGuard.Optional(RemittanceId, nameof(RemittanceId));

    public RecordStamp Stamp { get; } =
        Stamp ?? throw new ArgumentNullException(nameof(Stamp));

    private static int NonNegative(int value, string parameter) =>
        value < 0
            ? throw new ArgumentOutOfRangeException(parameter)
            : value;
}

public sealed record AuditEventRecord(
    string Id,
    string ActorId,
    string Purpose,
    string Action,
    string TargetKind,
    string TargetId,
    DateTimeOffset At,
    string RequestHash,
    string? PreviousHash,
    RecordStamp Stamp)
{
    public string Id { get; } =
        DomainGuard.Required(Id, nameof(Id));

    public string ActorId { get; } =
        DomainGuard.Required(ActorId, nameof(ActorId));

    public string Purpose { get; } =
        DomainGuard.Required(Purpose, nameof(Purpose));

    public string Action { get; } =
        DomainGuard.Required(Action, nameof(Action));

    public string TargetKind { get; } =
        DomainGuard.Required(TargetKind, nameof(TargetKind));

    public string TargetId { get; } =
        DomainGuard.Required(TargetId, nameof(TargetId));

    public DateTimeOffset At { get; } = At.ToUniversalTime();

    public string RequestHash { get; } =
        RequireHash(RequestHash, nameof(RequestHash));

    public string? PreviousHash { get; } =
        PreviousHash is null
            ? null
            : RequireHash(PreviousHash, nameof(PreviousHash));

    public RecordStamp Stamp { get; } =
        Stamp ?? throw new ArgumentNullException(nameof(Stamp));

    private static string RequireHash(
        string value,
        string parameter)
    {
        if (value is null ||
            value.Length != 64 ||
            value.Any(c =>
                !((c >= '0' && c <= '9') ||
                  (c >= 'a' && c <= 'f'))))
            throw new ArgumentException(
                "Canonical lowercase SHA-256 required.",
                parameter);

        return value;
    }
}
