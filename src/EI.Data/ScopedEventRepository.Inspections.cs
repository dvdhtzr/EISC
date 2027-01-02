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

    /// <summary>An amendment or destruction request, or the supervisor's decision on an amendment.</summary>
    public Task<string> RecordRecordsRequestAsync(RepositoryIdentity identity, string caseId, JsonElement body, CancellationToken ct = default) =>
        DocumentAsync(identity,
            $"SELECT eisc_records_request({identity.ActorId},{caseId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    /// <summary>The closed cases an administrator may approve for disposal, and the approvals.</summary>
    public Task<string> ReadDisposalsAsync(RepositoryIdentity identity, string register, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_disposal_list({identity.ActorId},CAST({register} AS jsonb))::text AS \"Value\"", ct);

    /// <summary>The supervisor carries out an approved disposal. <paramref name="beforeCommit"/> writes the register.</summary>
    public Task<string> CarryOutDisposalAsync(RepositoryIdentity identity, string caseId, JsonElement body,
        Func<string, CancellationToken, Task> beforeCommit, CancellationToken ct = default) =>
        DocumentAsync(identity,
            $"SELECT eisc_disposal_carry_out({identity.ActorId},{caseId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct,
            beforeCommit);

    /// <summary>An administrator's approval of the disposal of a closed case whose retention has passed.</summary>
    public Task<string> ApproveDisposalAsync(RepositoryIdentity identity, JsonElement body, CancellationToken ct = default) =>
        DocumentAsync(identity,
            $"SELECT eisc_disposal_approve({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    /// <summary>The exposures of the cases the supervisor has.</summary>
    public Task<string> ReadExposuresAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_exposure_list({identity.ActorId})::text AS \"Value\"", ct);

    /// <summary>One exposure, with everyone the audit history shows acting on what it covers.</summary>
    public Task<string> ReadExposureAsync(RepositoryIdentity identity, string exposureId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_exposure_read({identity.ActorId},{exposureId})::text AS \"Value\"", ct);

    /// <summary>Opens an exposure, records a notification or its receipt, or closes it.</summary>
    public Task<string> RecordExposureAsync(RepositoryIdentity identity, JsonElement body, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_exposure_record({identity.ActorId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct);

    /// <summary>The requests not yet delivered, on the cases the actor records them for.</summary>
    public Task<string> ReadInspectionQueueAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_inspection_queue({identity.ActorId})::text AS \"Value\"", ct);
}
