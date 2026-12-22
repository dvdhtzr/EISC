using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class DeterministicPolicyToolsTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Today = new(2026, 10, 26);

    private static readonly RecordStamp Stamp = new("AGY-A", Now, "OSC-001");

    private static readonly CaseRecord Case =
        new("DEMO-001", "CHD-001", null, new DateOnly(2026, 9, 1),
            "OSC-001", "active", Stamp);

    private static JurisdictionPolicyPack Pack(
        string ruleId, DateOnly? from = null, DateOnly? to = null) =>
        new("NYC-NY", "2026.1", from ?? new DateOnly(2026, 1, 1), to,
            "BUNDLE-1", new Dictionary<string, string> { [ruleId] = "enabled" });

    private static void AssertProvenance<T>(
        PolicyToolResult<T> result, string ruleId)
    {
        Assert.Equal(ruleId, result.RuleId);
        Assert.Equal("NYC-NY", result.Jurisdiction);
        Assert.Equal("2026.1", result.PolicyVersion);
        Assert.Equal("BUNDLE-1", result.SourceBundleId);
    }

    /// <summary>
    /// Each tool must refuse a pack that lacks its own rule, and a pack
    /// that is not effective on the tool's own policy date.
    /// </summary>
    private static void AssertPolicyRequired(
        string ruleId, DateOnly policyDate, Action<JurisdictionPolicyPack> run)
    {
        run(Pack(ruleId, policyDate, policyDate));

        var missing = Assert.Throws<InvalidOperationException>(() =>
            run(Pack("another.rule")));
        Assert.Contains(ruleId, missing.Message);
        Assert.Contains("NYC-NY", missing.Message);

        Assert.Throws<InvalidOperationException>(() =>
            run(Pack(ruleId, policyDate.AddDays(1))));
        Assert.Throws<InvalidOperationException>(() =>
            run(Pack(ruleId, to: policyDate.AddDays(-1))));
        Assert.Throws<ArgumentNullException>(() => run(null!));
    }

    [Fact]
    public void Referral_deadline_uses_policy_effective_on_referral_date()
    {
        var snapshot = new CaseSnapshot(Case, Array.Empty<CaseEvent>());

        var result = DeterministicPolicyTools.ReferralDeadline(
            snapshot, Pack(PolicyRuleIds.ReferralDay45));

        Assert.Equal(new DateOnly(2026, 10, 15), result.Value);
        AssertProvenance(result, PolicyRuleIds.ReferralDay45);

        AssertPolicyRequired(
            PolicyRuleIds.ReferralDay45, Case.ReferralDate,
            pack => DeterministicPolicyTools.ReferralDeadline(snapshot, pack));
    }

    [Fact]
    public void Consent_decision_uses_policy_effective_on_request_date()
    {
        var request = new ConsentRequest(
            "AGY-A", Case.Id, "SPEECH", "evaluation",
            "EVALUATOR-001", new[] { "health_report" }, "written", Now);

        var consent = new ConsentRecord(
            "CONSENT-001", Case.Id, "SPEECH", "evaluation",
            new[] { "EVALUATOR-001" }, new[] { "health_report" },
            "written", "PRN-001", Now.AddDays(-1), null, 1,
            "BLOB-CONSENT", Stamp);

        var evidence = new ConsentEvidence(
            "AGY-A", Case.Id, "CONSENT-001", 1,
            "BLOB-CONSENT", "PRN-001", true, true);

        var result = DeterministicPolicyTools.Consent(
            request, consent, evidence, Pack(PolicyRuleIds.ConsentScope));

        Assert.True(result.Value.Allowed);
        AssertProvenance(result, PolicyRuleIds.ConsentScope);

        Assert.False(DeterministicPolicyTools.Consent(
            request, null, evidence,
            Pack(PolicyRuleIds.ConsentScope)).Value.Allowed);

        AssertPolicyRequired(
            PolicyRuleIds.ConsentScope, Today,
            pack => DeterministicPolicyTools.Consent(
                request, consent, evidence, pack));
    }

    [Fact]
    public void Eligibility_evidence_retains_blocking_owner_and_provenance()
    {
        var result = DeterministicPolicyTools.EligibilityEvidence(
            Case, Array.Empty<HealthEvidence>(), "EVAL-001",
            Pack(PolicyRuleIds.EligibilityEvidence), Today);

        Assert.True(result.Value.Blocked);
        Assert.Equal("missing_signed_health_evidence", result.Value.Reason);
        Assert.Equal("EVAL-001", result.Value.FollowupOwnerId);
        AssertProvenance(result, PolicyRuleIds.EligibilityEvidence);

        AssertPolicyRequired(
            PolicyRuleIds.EligibilityEvidence, Today,
            pack => DeterministicPolicyTools.EligibilityEvidence(
                Case, Array.Empty<HealthEvidence>(), "EVAL-001", pack, Today));
    }

    [Fact]
    public void Authorization_change_uses_policy_effective_on_business_date()
    {
        var current = new AuthorizationRecord(
            "AUTH-001", "SPEECH",
            new DateWindow(Today.AddDays(-10), Today.AddMonths(3)),
            40, 1, Stamp);

        var request = new ParentSignedChange(
            "AGY-A", "SPEECH", "AUTH-001", 1, Now.AddDays(-2),
            "PRN-001", "SIGNATURE", "1x weekly", true, true);

        var result = DeterministicPolicyTools.AuthorizationChange(
            current, request, null, Today, Now,
            Pack(PolicyRuleIds.AuthorizationChange));

        Assert.Same(current, result.Value.Current);
        Assert.Equal("awaiting_approved_change", result.Value.Reason);
        AssertProvenance(result, PolicyRuleIds.AuthorizationChange);

        AssertPolicyRequired(
            PolicyRuleIds.AuthorizationChange, Today,
            pack => DeterministicPolicyTools.AuthorizationChange(
                current, request, null, Today, Now, pack));
    }

    [Fact]
    public void Transition_schedule_uses_policy_effective_on_policy_date()
    {
        var birth = new DateOnly(2024, 3, 4);

        // Synthetic calendar conventions, not production policy.
        var rule = new PolicyRule(
            "POL-TRANSITION", "SYNTHETIC", "transition",
            "SYNTHETIC-TRANSITION-POLICY", "fixture",
            new DateOnly(2026, 1, 1), null,
            """
            {
              "late_referral_days_before_birthday": 90,
              "cpse_eligibility_bands": [{
                "birth_start": "2024-01-01",
                "birth_end": "2024-06-30",
                "eligibility_start": "2027-01-01",
                "eligibility_end": "2027-08-31"
              }]
            }
            """, 1, Stamp);

        var result = DeterministicPolicyTools.TransitionSchedule(
            Case, birth, Today, rule, Pack(PolicyRuleIds.TransitionReadiness));

        Assert.Equal(
            new DateOnly(2027, 1, 1), result.Value.CpseEligibility.Start);
        Assert.Equal("POL-TRANSITION", result.Value.PolicyId);
        AssertProvenance(result, PolicyRuleIds.TransitionReadiness);

        AssertPolicyRequired(
            PolicyRuleIds.TransitionReadiness, Today,
            pack => DeterministicPolicyTools.TransitionSchedule(
                Case, birth, Today, rule, pack));
    }

    [Fact]
    public void Revenue_claim_uses_policy_effective_on_service_date()
    {
        var input = new RevenueClaimInput(
            "AGY-A", "CASE-1", "SERVICE-1", "CLAIM-1",
            RevenueActivity.Coordination,
            RevenueUnitBasis.CoordinationMinutes,
            new DateOnly(2026, 10, 1), 2,
            new RevenueRateEvidence(
                "RATE-1", 1, new DateOnly(2026, 1, 1), null,
                "USD", 38.18m, true, "RATE-EVIDENCE"),
            (IEnumerable<RevenueRateModifier>)
                new[] { new RevenueRateModifier("STANDARD", 1m, true) },
            new RevenueEligibilityEvidence(
                true, true, true, true, true, true, true, true, true,
                false, "CLAIM-EVIDENCE"),
            Now);

        var result = DeterministicPolicyTools.ReceiveRevenueClaim(
            input, Pack(PolicyRuleIds.BillingEligibility));

        Assert.Equal("CLAIM-1", result.Value.Claim.ClaimId);
        Assert.Equal(76.36m, result.Value.Claim.CalculatedAmount);
        AssertProvenance(result, PolicyRuleIds.BillingEligibility);

        AssertPolicyRequired(
            PolicyRuleIds.BillingEligibility, input.ServiceDate,
            pack => DeterministicPolicyTools.ReceiveRevenueClaim(input, pack));
    }

    [Fact]
    public void Catalog_describes_every_rule_once_and_never_mutates_state()
    {
        Assert.Equal(
            new[]
            {
                (PolicyRuleIds.ReferralDay45, "intake"),
                (PolicyRuleIds.ConsentScope, "evaluation"),
                (PolicyRuleIds.EligibilityEvidence, "evaluation"),
                (PolicyRuleIds.AuthorizationChange, "service"),
                (PolicyRuleIds.BillingEligibility, "billing"),
                (PolicyRuleIds.RevenueCalculation, "billing"),
                (PolicyRuleIds.TransitionReadiness, "transition")
            },
            DeterministicRuleTools.Catalog
                .Select(tool => (tool.Id, tool.WorkflowStage)).ToArray());

        Assert.All(DeterministicRuleTools.Catalog, tool =>
        {
            Assert.False(tool.MutatesState);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            Assert.False(string.IsNullOrWhiteSpace(tool.InputContract));
            Assert.False(string.IsNullOrWhiteSpace(tool.OutputContract));
        });
    }
}
