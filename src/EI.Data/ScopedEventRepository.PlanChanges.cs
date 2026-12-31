using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

/// <summary>A change to the family plan that someone asked for. It changes nothing by itself.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlanChangeRequest(string? Id, string? ServiceId, string? Kind, string? Discipline, string? AskedBy, DateOnly? AskedOn,
    string? Reason, string? CurrentDelivery, string? Requested, int? WeeklyVisits, string? FamilyPriority, DateOnly? WantedFrom);

/// <summary>One step of a change request: its routing, the decision, or that the family was told.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlanChangeStep(string? Step, DateOnly? OccurredOn, string? Reference, string? Note, string? RightsFollowUp);

public sealed record PlanChangeAttention(string CaseId, string? ServiceId, string Kind, DateOnly? DueOn);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions PlanChangeJson = new(JsonSerializerDefaults.Web);

    public Task<string> ReadPlanChangesAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_plan_change_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RequestPlanChangeAsync(RepositoryIdentity identity, string caseId, PlanChangeRequest request, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(request, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_plan_change_add({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordPlanChangeStepAsync(RepositoryIdentity identity, string caseId, string requestId, PlanChangeStep step,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(step, PlanChangeJson);
        return DocumentAsync(identity,
            $"SELECT eisc_plan_change_record({identity.ActorId},{caseId},{requestId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    // The change requests of the coordinator's open cases that still wait for something.
    private static Task<PlanChangeAttention[]> ReadPlanChangeAttentionAsync(EiscDbContext db, RepositoryIdentity identity, CancellationToken ct) =>
        db.Database.SqlQuery<PlanChangeAttention>(
            $"SELECT case_id AS \"CaseId\",service_id AS \"ServiceId\",kind AS \"Kind\",due_on AS \"DueOn\" FROM eisc_plan_change_attention({identity.ActorId})")
            .ToArrayAsync(ct);
}
