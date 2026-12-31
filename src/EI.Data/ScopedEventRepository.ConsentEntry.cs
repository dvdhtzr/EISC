using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>A consent as the form shows it, for one service and one purpose.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SignedConsent(string? Id, string? DocumentId, string? ServiceId, string? Purpose, string? SignerId, DateOnly? SignedOn,
    IReadOnlyList<string?>? Recipients, IReadOnlyList<string?>? Fields, string? Channel);

/// <summary>The family refused a purpose. ToldOn is the day that they told the agency, and Source says how.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConsentRefusal(string? Id, string? ServiceId, string? Purpose, DateOnly? ToldOn, string? Source);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConsentWithdrawal(string? Id, DateOnly? ToldOn, string? Source);

/// <summary>The first authorization of a service, when it arrives after the plan.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LateAuthorization(string? Id, string? ServiceId, string? DocumentId, string? Number, DateOnly? StartsOn, DateOnly? EndsOn, int? Units);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadConsentEntriesAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_consent_entry_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> EnterConsentAsync(RepositoryIdentity identity, string caseId, SignedConsent consent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(consent);
        string[] recipients = [.. (consent.Recipients ?? []).Select(x => x?.Trim() ?? "")];
        string[] fields = [.. (consent.Fields ?? []).Select(x => x?.Trim() ?? "")];
        var signed = OptionalDay("signed", consent.SignedOn);
        return DocumentAsync(identity, $"""
            SELECT eisc_consent_entry_add({identity.ActorId},{caseId},{consent.Id ?? ""},{consent.ServiceId ?? ""},{consent.Purpose ?? ""},
                {consent.DocumentId ?? ""},{consent.SignerId ?? ""},{signed},{recipients},{fields},{consent.Channel ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> DecideConsentAsync(RepositoryIdentity identity, string caseId, string entryId, PlanDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return DocumentAsync(identity, $"""
            SELECT eisc_consent_entry_decide({identity.ActorId},{caseId},{entryId},{decision.Id ?? ""},{decision.Decision ?? ""},
                {decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> RefuseConsentAsync(RepositoryIdentity identity, string caseId, ConsentRefusal refusal, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        var told = OptionalDay("told", refusal.ToldOn);
        return DocumentAsync(identity, $"""
            SELECT eisc_consent_entry_limit({identity.ActorId},{caseId},{refusal.Id ?? ""},{refusal.ServiceId ?? ""},{refusal.Purpose ?? ""},
                NULL,{told},{refusal.Source ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> WithdrawConsentAsync(RepositoryIdentity identity, string caseId, string consentId, ConsentWithdrawal withdrawal,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(withdrawal);
        var told = OptionalDay("told", withdrawal.ToldOn);
        return DocumentAsync(identity, $"""
            SELECT eisc_consent_entry_limit({identity.ActorId},{caseId},{withdrawal.Id ?? ""},NULL,NULL,
                {consentId},{told},{withdrawal.Source ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> EnterAuthorizationAsync(RepositoryIdentity identity, string caseId, LateAuthorization authorization,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        var starts = OptionalDay("starts", authorization.StartsOn);
        var ends = OptionalDay("ends", authorization.EndsOn);
        return DocumentAsync(identity, $"""
            SELECT eisc_authorization_entry_add({identity.ActorId},{caseId},{authorization.Id ?? ""},{authorization.ServiceId ?? ""},
                {authorization.DocumentId ?? ""},{authorization.Number?.Trim() ?? ""},{starts},{ends},{authorization.Units ?? 0})::text AS "Value"
            """, ct);
    }

    public Task<string> DecideAuthorizationAsync(RepositoryIdentity identity, string caseId, string entryId, PlanDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return DocumentAsync(identity, $"""
            SELECT eisc_authorization_entry_decide({identity.ActorId},{caseId},{entryId},{decision.Id ?? ""},{decision.Decision ?? ""},
                {decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }
}
