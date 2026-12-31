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

/// <summary>The official plan and authorization for an approved change.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfficialPlanChange(string? Id, string? PlanDocumentId, string? AuthorizationDocumentId, DateOnly? EffectiveOn, string? Frequency,
    int? WeeklyVisits, int? Minutes, string? Mode, string? Location, DateOnly? AuthorizationEndsOn, int? AuthorizationUnits);

/// <summary>A supervisor's decision on an official change.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfficialPlanChangeReview(string? Id, string? Decision, string? Finding);

public sealed record SupplementalAuthorization(string? Id, string? DocumentId, string? Number, DateOnly? AuthorizedOn);

public sealed record SupplementalEvaluationEvent(string? Id, string? Kind, DateOnly? OccurredOn, string? Detail);

/// <summary>Putting an approved official change in effect takes no details.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlanChangeEffect;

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

    public Task<string> EnterOfficialPlanChangeAsync(RepositoryIdentity identity, string caseId, string requestId, OfficialPlanChange change,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(change, PlanChangeJson);
        return DocumentAsync(identity,
            $"SELECT eisc_plan_change_enter_official({identity.ActorId},{caseId},{requestId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> ReviewOfficialPlanChangeAsync(RepositoryIdentity identity, string caseId, string requestId, OfficialPlanChangeReview review,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(review, PlanChangeJson);
        return DocumentAsync(identity,
            $"SELECT eisc_plan_change_review_official({identity.ActorId},{caseId},{requestId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> EnterSupplementalAuthorizationAsync(RepositoryIdentity identity, string caseId, string requestId,
        SupplementalAuthorization authorization, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(authorization, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_supplemental_enter({identity.ActorId},{caseId},{requestId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> ReviewSupplementalAuthorizationAsync(RepositoryIdentity identity, string caseId, string requestId,
        OfficialPlanChangeReview review, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(review, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_supplemental_review({identity.ActorId},{caseId},{requestId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordSupplementalEvaluationAsync(RepositoryIdentity identity, string caseId, string requestId,
        SupplementalEvaluationEvent evaluationEvent, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(evaluationEvent, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_supplemental_event({identity.ActorId},{caseId},{requestId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> PutPlanChangeInEffectAsync(RepositoryIdentity identity, string caseId, string requestId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_plan_change_put_in_effect({identity.ActorId},{caseId},{requestId})::text AS \"Value\"", ct);

    // The change requests of the coordinator's open cases that still wait for something.
    private static Task<PlanChangeAttention[]> ReadPlanChangeAttentionAsync(EiscDbContext db, RepositoryIdentity identity, CancellationToken ct) =>
        db.Database.SqlQuery<PlanChangeAttention>(
            $"SELECT case_id AS \"CaseId\",service_id AS \"ServiceId\",kind AS \"Kind\",due_on AS \"DueOn\" FROM eisc_plan_change_attention({identity.ActorId})")
            .ToArrayAsync(ct);
}
