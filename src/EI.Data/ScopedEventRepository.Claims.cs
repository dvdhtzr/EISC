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

/// <summary>One step of a claim: approval by a supervisor, release or submission by the biller.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClaimStep(string? Id, string? Kind, string? ClaimId, string? Step, string? Note, string? SubmittedOn, string? Reference);

public sealed partial class ScopedEventRepository
{
    private static readonly string[] ClaimConflicts =
    [
        "evaluation_claim_reused", "evaluation_claimed", "evaluation_not_completed", "evaluation_claim_withdrawn", "claim_case_closed",
        "visit_claim_reused", "visit_claimed", "visit_not_billable", "delivered_visit_voided", "visit_claim_withdrawn",
        "claim_step_reused", "claim_withdrawn", "claim_released", "claim_held", "claim_approved", "claim_reviewer_not_independent",
        "claim_not_approved", "claim_changed_since_approval", "claim_not_released", "claim_submitted", "claim_reference_used",
        "filing_limit_passed", "relief_limit_passed", "claim_payment_reused", "claim_not_submitted", "payer_outcome_nothing_to_correct",
        "payer_outcome_needs_correction", "claim_no_payment_decision", "remittance_reference_used", "remittance_confirmed",
        "filing_relief_submitted", "filing_limit_unknown", "filing_relief_recorded"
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

    /// <summary>A supervisor approves a claim; its biller releases it and records its submission.</summary>
    public Task<string> RecordClaimStepAsync(RepositoryIdentity identity, string caseId, ClaimStep step, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(step, PlanChangeJson);
        return BillingAuthorityAsync(identity, $"SELECT eisc_claims_step({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct,
            ClaimConflicts);
    }

    /// <summary>
    /// What happened after a claim's submission: the payer's decision or its correction and a remittance, which its biller
    /// records, and the remittance's confirmation, which a supervisor records. Relief from the filing limit comes before the
    /// submission. The database checks the shape of each kind.
    /// </summary>
    public Task<string> RecordClaimPaymentAsync(RepositoryIdentity identity, string caseId, JsonElement body, CancellationToken ct = default) =>
        BillingAuthorityAsync(identity,
            $"SELECT eisc_claims_payment({identity.ActorId},{caseId},CAST({body.GetRawText()} AS jsonb))::text AS \"Value\"", ct,
            ClaimConflicts);

    /// <summary>The claims of the cases the actor bills, or reviews the billing of.</summary>
    public Task<string> ReadClaimsQueueAsync(RepositoryIdentity identity, string role, CancellationToken ct = default) =>
        BillingAuthorityAsync(identity, $"SELECT eisc_claims_queue({identity.ActorId},{role})::text AS \"Value\"", ct, ClaimConflicts);
}
