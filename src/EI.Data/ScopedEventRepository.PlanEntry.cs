using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>What the signed plan says. Services include the ones that the family declined.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SignedPlan(string? Id, string? DocumentId, DateOnly? SignedOn, DateOnly? EffectiveFrom, DateOnly? EffectiveTo,
    IReadOnlyList<string?>? Outcomes, IReadOnlyList<SignedService?>? Services);

/// <summary>Service coordination has no weekly visits. Location is given only for a community place or a facility.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SignedService(string? Discipline, bool? Accepted, int? WeeklyVisits, int? Minutes, string? Mode, string? Location,
    FirstAuthorization? Authorization);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirstAuthorization(string? Number, DateOnly? StartsOn, DateOnly? EndsOn, int? Units);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlanDecision(string? Id, string? Decision, string? Finding);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions PlanJson = new(JsonSerializerDefaults.Web);

    public Task<string> ReadPlanEntriesAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_plan_entry_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> EnterPlanAsync(RepositoryIdentity identity, string caseId, SignedPlan plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string[] outcomes = [.. (plan.Outcomes ?? []).Select(x => x?.Trim() ?? "")];
        SignedService[] services = [.. (plan.Services ?? []).Select(x => x is null
            ? throw new ArgumentException("Invalid plan service.")
            : x with { Location = string.IsNullOrWhiteSpace(x.Location) ? null : x.Location.Trim() })];
        // PostgreSQL cannot store this character in JSON.
        if (outcomes.Concat(services.SelectMany(x => new[] { x.Discipline, x.Mode, x.Location, x.Authorization?.Number }))
            .Any(x => x?.Contains('\0') == true))
            throw new ArgumentException("Invalid plan text.");
        var signed = OptionalDay("signed", plan.SignedOn);
        var from = OptionalDay("from", plan.EffectiveFrom);
        var to = OptionalDay("to", plan.EffectiveTo);
        return DocumentAsync(identity, $"""
            SELECT eisc_plan_entry_add({identity.ActorId},{caseId},{plan.Id ?? ""},{plan.DocumentId ?? ""},{signed},{from},{to},
                {JsonSerializer.Serialize(outcomes, PlanJson)},{JsonSerializer.Serialize(services, PlanJson)})::text AS "Value"
            """, ct);
    }

    public Task<string> DecidePlanAsync(RepositoryIdentity identity, string caseId, string entryId, PlanDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return DocumentAsync(identity, $"""
            SELECT eisc_plan_entry_decide({identity.ActorId},{caseId},{entryId},{decision.Id ?? ""},{decision.Decision ?? ""},
                {decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }
}
