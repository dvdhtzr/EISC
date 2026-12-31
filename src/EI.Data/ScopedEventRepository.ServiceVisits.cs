using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>The start-status form of a service: a draft, or filed with its receipt.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ServiceStartStatus(string? Id, string? ServiceId, string? Step, DateOnly? OccurredOn, string? Reference, string? Note);

/// <summary>Leave of the provider of a service, as announced.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProviderLeave(string? Id, string? ServiceId, string? Provider, DateOnly? StartsOn, DateOnly? EndsOn, string? Note);

/// <summary>A visit of a service that did not happen.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MissedVisit(string? Id, string? ServiceId, DateOnly? MissedOn, string? Reason);

/// <summary>The visit that made up one missed visit.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MakeUpVisit(DateOnly? HeldOn, string? Reference);

/// <summary>A report that a service resumed.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ServiceResumption(string? Id, string? ServiceId, DateOnly? ResumedOn, string? ReportedBy, string? Note);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadServiceVisitsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_service_visits_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RecordServiceStartStatusAsync(RepositoryIdentity identity, string caseId, ServiceStartStatus status, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(status, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_service_visits_start({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordProviderLeaveAsync(RepositoryIdentity identity, string caseId, ProviderLeave leave, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(leave, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_service_visits_leave({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordMissedVisitAsync(RepositoryIdentity identity, string caseId, MissedVisit visit, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(visit, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_service_visits_missed({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordMakeUpVisitAsync(RepositoryIdentity identity, string caseId, string missedId, MakeUpVisit visit, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(visit, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_service_visits_make_up({identity.ActorId},{caseId},{missedId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordServiceResumptionAsync(RepositoryIdentity identity, string caseId, ServiceResumption resumption, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(resumption, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_service_visits_resumed({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }
}
