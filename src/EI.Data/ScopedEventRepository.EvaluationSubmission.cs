using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>One of submitted, returned, accepted and distributed, for one report version.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubmissionEvent(string? DocumentId, string? Event, DateOnly? OccurredOn, string? Reference, string? Note);

/// <summary>That a report version was sent to the parent, or that they received it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportDelivery(string? DocumentId, string? Step, DateOnly? OccurredOn, string? Method, string? Recipient, string? Note);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions SubmissionJson = new(JsonSerializerDefaults.Web);

    public Task<string> ReadSubmissionAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_submission_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RecordSubmissionEventAsync(RepositoryIdentity identity, string caseId, SubmissionEvent submission,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(submission, SubmissionJson);
        return DocumentAsync(identity, $"SELECT eisc_submission_record_event({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordReportDeliveryAsync(RepositoryIdentity identity, string caseId, ReportDelivery delivery, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(delivery, SubmissionJson);
        return DocumentAsync(identity, $"SELECT eisc_submission_record_delivery({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }
}
