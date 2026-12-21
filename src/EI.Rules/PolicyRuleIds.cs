namespace EI.Rules;

/// <summary>Stable policy vocabulary shared by jurisdiction packs and tools.</summary>
public static class PolicyRuleIds
{
    public const string ReferralDay45 = "intake.referral.day45";
    public const string ConsentScope = "evaluation.consent.scope";
    public const string EligibilityEvidence = "evaluation.eligibility.evidence";
    public const string AuthorizationChange = "service.authorization.change";
    public const string BillingEligibility = "billing.service.eligibility";
    public const string RevenueCalculation = "billing.revenue.calculation";
    public const string TransitionReadiness = "transition.readiness";
}

public sealed record DeterministicRuleTool(
    string Id,
    string WorkflowStage,
    string Description,
    string InputContract,
    string OutputContract,
    bool MutatesState);

/// <summary>
/// Descriptive tool surface for deterministic calculators. Discovery is
/// metadata only; execution remains explicitly wired by the host.
/// </summary>
public static class DeterministicRuleTools
{
    public static IReadOnlyList<DeterministicRuleTool> Catalog { get; } =
    [
        new(PolicyRuleIds.ReferralDay45, "intake",
            "Calculate the referral deadline from the referral date using the selected jurisdiction policy.",
            "CaseSnapshot + effective policy pack", "DateOnly deadline + rule provenance", false),
        new(PolicyRuleIds.ConsentScope, "evaluation",
            "Determine whether consent is present, current, verified and scoped to the requested service, purpose, recipient and fields.",
            "ConsentRequest + ConsentRecord + ConsentEvidence", "ConsentDecision with deterministic reason", false),
        new(PolicyRuleIds.EligibilityEvidence, "evaluation",
            "Evaluate whether required signed and verified evidence satisfies the selected evaluation policy.",
            "Case + evidence set + policy pack", "PacketDecision with blocking reason", false),
        new(PolicyRuleIds.AuthorizationChange, "service",
            "Determine whether an authorization change is effective as of a business date and known-time cutoff.",
            "Current authorization + signed request + approval + dates", "AuthorizationDecision with effective version", false),
        new(PolicyRuleIds.BillingEligibility, "billing",
            "Check service, authorization, documentation and eligibility prerequisites before billing.",
            "RevenueEligibility + policy snapshot", "Eligibility holds or releasable result", false),
        new(PolicyRuleIds.RevenueCalculation, "billing",
            "Calculate deterministic units and amounts from service minutes, rates and policy terms.",
            "Service record + rate policy + dated facts", "Immutable calculation with policy provenance", false),
        new(PolicyRuleIds.TransitionReadiness, "transition",
            "Evaluate transition readiness and return the earliest applicable action without inferring missing facts.",
            "Case facts + policy rules + effective date", "Readiness result with rule IDs and blockers", false)
    ];
}
