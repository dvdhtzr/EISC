using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>A claim for one evaluation: the core evaluation, or a supplemental one with its evaluator.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EvaluationClaim(string? Id, string? Evaluation, string? RequestId, string? EvaluatorId);

/// <summary>Why a claim opened by mistake is withdrawn.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClaimWithdrawal(string? Reason);

/// <summary>A claim for one delivered visit.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VisitClaim(string? Id, string? VisitId);

public sealed partial class ScopedEventRepository
{
    private static readonly string[] ClaimConflicts =
    [
        "evaluation_claim_reused", "evaluation_claimed", "evaluation_not_completed", "evaluation_claim_withdrawn", "claim_case_closed",
        "visit_claim_reused", "visit_claimed", "visit_not_billable", "delivered_visit_voided", "visit_claim_withdrawn"
    ];

    public Task<string> ReadClaimsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        BillingAuthorityAsync(identity, $"SELECT eisc_claims_read({identity.ActorId},{caseId})::text AS \"Value\"", ct, ClaimConflicts);

    public Task<string> OpenEvaluationClaimAsync(RepositoryIdentity identity, string caseId, EvaluationClaim claim, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(claim, PlanChangeJson);
        return BillingAuthorityAsync(identity, $"SELECT eisc_claims_evaluation({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct,
            ClaimConflicts);
    }

    public Task<string> WithdrawEvaluationClaimAsync(RepositoryIdentity identity, string caseId, string claimId, ClaimWithdrawal withdrawal,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(withdrawal, PlanChangeJson);
        return BillingAuthorityAsync(identity,
            $"SELECT eisc_claims_evaluation_void({identity.ActorId},{caseId},{claimId},{body}::jsonb)::text AS \"Value\"", ct, ClaimConflicts);
    }

    public Task<string> OpenVisitClaimAsync(RepositoryIdentity identity, string caseId, VisitClaim claim, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(claim, PlanChangeJson);
        return BillingAuthorityAsync(identity, $"SELECT eisc_claims_visit({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct,
            ClaimConflicts);
    }

    public Task<string> WithdrawVisitClaimAsync(RepositoryIdentity identity, string caseId, string claimId, ClaimWithdrawal withdrawal,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(withdrawal, PlanChangeJson);
        return BillingAuthorityAsync(identity,
            $"SELECT eisc_claims_visit_void({identity.ActorId},{caseId},{claimId},{body}::jsonb)::text AS \"Value\"", ct, ClaimConflicts);
    }
}
