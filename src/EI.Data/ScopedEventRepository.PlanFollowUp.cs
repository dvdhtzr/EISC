using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

/// <summary>A six-month or yearly review of the plan, booked or held.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlanReviewStep(string? Id, string? Kind, string? Step, DateOnly? OccurredOn, string? Note);

/// <summary>A progress report asked of a provider.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProgressReportRequest(string? Id, string? ServiceId, string? AskedOf, DateOnly? AskedOn, string? Reason);

/// <summary>The progress report arrived.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProgressReportReceipt(DateOnly? ReceivedOn, string? Note);

/// <summary>What the coordinator did after the family withdrew a consent.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConsentWithdrawalFollowUp(DateOnly? DoneOn, string[]? Actions, string? Note);

public sealed record FollowUpAttention(string CaseId, string? ServiceId, string Kind, string Priority, DateOnly? DueOn);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadPlanFollowUpAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_follow_up_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RecordPlanReviewAsync(RepositoryIdentity identity, string caseId, PlanReviewStep step, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(step, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_follow_up_review({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> AskProgressReportAsync(RepositoryIdentity identity, string caseId, ProgressReportRequest request, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(request, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_follow_up_report({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> ReceiveProgressReportAsync(RepositoryIdentity identity, string caseId, string reportId, ProgressReportReceipt receipt,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(receipt, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_follow_up_receipt({identity.ActorId},{caseId},{reportId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> FollowUpWithdrawalAsync(RepositoryIdentity identity, string caseId, string consentId, ConsentWithdrawalFollowUp followUp,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(followUp, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_follow_up_withdrawal({identity.ActorId},{caseId},{consentId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    // Reviews and withdrawals of the coordinator's open cases, worked out each time the queue is read.
    private static Task<FollowUpAttention[]> ReadFollowUpAttentionAsync(EiscDbContext db, RepositoryIdentity identity, CancellationToken ct) =>
        db.Database.SqlQuery<FollowUpAttention>(
            $"SELECT case_id AS \"CaseId\",service_id AS \"ServiceId\",kind AS \"Kind\",priority AS \"Priority\",due_on AS \"DueOn\" FROM eisc_follow_up_attention({identity.ActorId})")
            .ToArrayAsync(ct);
}
