using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>A visit of the evaluation. The id comes from the browser, so a repeated save is one visit.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VisitPlan(string? Id, DateTimeOffset? Start, int? Minutes, string? Place, string? EvaluatorId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VisitCancellation(string? CancelledBy, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VisitCompletion(string? Note);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportMeasurement(string? Domain, string? Instrument, string? Unit);

/// <summary>What one version of a report says, as an evaluator typed it in.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportDetails(string? DocumentId, string? ChildName, DateOnly? BirthDate, DateOnly? EvaluatedOn, int? AgeMonths,
    ReportMeasurement[]? Measurements);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions VisitJson = new(JsonSerializerDefaults.Web);

    public Task<string> ReadVisitsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_visit_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> PlanVisitAsync(RepositoryIdentity identity, string caseId, VisitPlan plan, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(plan, VisitJson);
        return DocumentAsync(identity, $"SELECT eisc_visit_plan({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> CancelVisitAsync(RepositoryIdentity identity, string caseId, string visitId, VisitCancellation cancellation,
        CancellationToken ct = default) => OutcomeAsync(identity, caseId, visitId, "cancelled", JsonSerializer.Serialize(cancellation, VisitJson), ct);

    public Task<string> CompleteVisitAsync(RepositoryIdentity identity, string caseId, string visitId, VisitCompletion completion,
        CancellationToken ct = default) => OutcomeAsync(identity, caseId, visitId, "completed", JsonSerializer.Serialize(completion, VisitJson), ct);

    public Task<string> RecordReportDetailsAsync(RepositoryIdentity identity, string caseId, ReportDetails details, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(details, VisitJson);
        return DocumentAsync(identity, $"SELECT eisc_visit_record_details({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    private Task<string> OutcomeAsync(RepositoryIdentity identity, string caseId, string visitId, string outcome, string body, CancellationToken ct) =>
        DocumentAsync(identity,
            $"SELECT eisc_visit_record_outcome({identity.ActorId},{caseId},{visitId},{outcome},{body}::jsonb)::text AS \"Value\"", ct);
}
