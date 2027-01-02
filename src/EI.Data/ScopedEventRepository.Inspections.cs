using System.Text.Json;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    /// <summary>The parent inspection requests of a case, with their due dates, deliveries and disputes.</summary>
    public Task<string> ReadInspectionsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_inspection_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    /// <summary>
    /// A request, its delivery or a dispute. The coordinator or a supervisor records requests and disputes; only a
    /// supervisor with the audit export delivers. The database checks the shape of each kind.
    /// </summary>
    public Task<string> RecordInspectionAsync(RepositoryIdentity identity, string caseId, JsonElement body, CancellationToken ct = default) =>
        DocumentAsync(identity,
            $"SELECT eisc_inspection_record({identity.ActorId},{caseId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    /// <summary>The retention dates of a case and its legal holds.</summary>
    public Task<string> ReadRecordsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_records_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    /// <summary>A legal hold placed or lifted by a supervisor with the reviewer export of the case.</summary>
    public Task<string> RecordHoldAsync(RepositoryIdentity identity, string caseId, JsonElement body, CancellationToken ct = default) =>
        DocumentAsync(identity,
            $"SELECT eisc_records_hold({identity.ActorId},{caseId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    /// <summary>The requests not yet delivered, on the cases the actor records them for.</summary>
    public Task<string> ReadInspectionQueueAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_inspection_queue({identity.ActorId})::text AS \"Value\"", ct);
}
