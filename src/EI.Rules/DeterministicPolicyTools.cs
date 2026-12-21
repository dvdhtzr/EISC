using EI.Domain;

namespace EI.Rules;

public sealed record PolicyToolResult<T>(
    T Value,
    string RuleId,
    string Jurisdiction,
    string PolicyVersion,
    string SourceBundleId);

/// <summary>
/// Explicit adapters from policy-pack selection to existing deterministic
/// calculators. No model, reflection or dynamic rule execution is involved.
/// </summary>
public static class DeterministicPolicyTools
{
    public static PolicyToolResult<DateOnly> ReferralDeadline(
        CaseSnapshot snapshot,
        JurisdictionPolicyPack policy)
    {
        RequirePolicy(policy, PolicyRuleIds.ReferralDay45, snapshot.Case.ReferralDate);
        return Wrap(ReferralDeadlines.Day45(snapshot), PolicyRuleIds.ReferralDay45, policy);
    }

    public static PolicyToolResult<ConsentDecision> Consent(
        ConsentRequest request,
        ConsentRecord? consent,
        ConsentEvidence? evidence,
        JurisdictionPolicyPack policy)
    {
        RequirePolicy(policy, PolicyRuleIds.ConsentScope, DateOnly.FromDateTime(request.AsOf.UtcDateTime));
        return Wrap(ConsentRules.Evaluate(request, consent, evidence), PolicyRuleIds.ConsentScope, policy);
    }

    public static PolicyToolResult<PacketDecision> EligibilityEvidence(
        CaseRecord caseRecord,
        IEnumerable<HealthEvidence> evidence,
        string followupOwnerId,
        JurisdictionPolicyPack policy,
        DateOnly asOf)
    {
        RequirePolicy(policy, PolicyRuleIds.EligibilityEvidence, asOf);
        return Wrap(EvaluationRules.EvaluateHealthEvidence(caseRecord, evidence, followupOwnerId), PolicyRuleIds.EligibilityEvidence, policy);
    }

    public static PolicyToolResult<AuthorizationDecision> AuthorizationChange(
        AuthorizationRecord current,
        ParentSignedChange request,
        ApprovedAuthorizationChange? approval,
        DateOnly businessDate,
        DateTimeOffset knownAsOf,
        JurisdictionPolicyPack policy)
    {
        RequirePolicy(policy, PolicyRuleIds.AuthorizationChange, businessDate);
        return Wrap(AuthorizationRules.Evaluate(current, request, approval, businessDate, knownAsOf), PolicyRuleIds.AuthorizationChange, policy);
    }

    public static PolicyToolResult<TransitionSchedule> TransitionSchedule(
        CaseRecord caseRecord,
        DateOnly birthDate,
        DateOnly policyDate,
        PolicyRule policy,
        JurisdictionPolicyPack pack)
    {
        RequirePolicy(pack, PolicyRuleIds.TransitionReadiness, policyDate);
        return Wrap(TransitionRules.Schedule(caseRecord, birthDate, policyDate, policy), PolicyRuleIds.TransitionReadiness, pack);
    }

    public static PolicyToolResult<RevenueClaimDecision> ReceiveRevenueClaim(
        RevenueClaimInput input,
        JurisdictionPolicyPack policy)
    {
        RequirePolicy(policy, PolicyRuleIds.BillingEligibility, input.ServiceDate);
        return Wrap(RevenueClaim.Receive(input), PolicyRuleIds.BillingEligibility, policy);
    }

    private static void RequirePolicy(JurisdictionPolicyPack policy, string ruleId, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!policy.AppliesOn(date) || !policy.Rules.ContainsKey(ruleId))
            throw new InvalidOperationException($"Policy rule '{ruleId}' is not effective for {policy.Jurisdiction} on {date:yyyy-MM-dd}.");
    }

    private static PolicyToolResult<T> Wrap<T>(T value, string ruleId, JurisdictionPolicyPack policy) =>
        new(value, ruleId, policy.Jurisdiction, policy.Version, policy.SourceBundleId);
}
