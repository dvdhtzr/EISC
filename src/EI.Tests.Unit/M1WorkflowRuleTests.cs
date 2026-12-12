using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M1WorkflowRuleTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Today =
        new(2026, 10, 26);

    private static readonly RecordStamp Stamp =
        new("AGY-A", Now, "OSC-001");

    private static readonly CaseRecord Case =
        new("DEMO-001", "CHD-001", null,
            new DateOnly(2026, 9, 1),
            "OSC-001", "active", Stamp);

    private static PolicyRule Policy(
        string activity,
        int days,
        bool inclusive,
        DateOnly? end = null)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new
            {
                calendar_days = days,
                anchor_is_day_one = inclusive
            });

        return new PolicyRule(
            "POL-" + activity,
            "SYNTHETIC",
            activity,
            "SYNTHETIC-POLICY",
            "fixture",
            new DateOnly(2026, 1, 1),
            end,
            json,
            1,
            Stamp);
    }

    [Fact]
    public void Clock_preserves_anchor_convention_and_policy_source()
    {
        var anchor = new DateOnly(2026, 9, 1);

        var inclusive = CalendarRules.Evaluate(
            anchor, Today, Policy("contact", 2, true));

        var exclusive = CalendarRules.Evaluate(
            anchor, Today, Policy("contact", 2, false));

        Assert.Equal(new DateOnly(2026, 9, 2), inclusive.Due);
        Assert.Equal(new DateOnly(2026, 9, 3), exclusive.Due);
        Assert.Equal(anchor, inclusive.Anchor);
        Assert.Equal("POL-contact", inclusive.PolicyId);
        Assert.Equal(1, inclusive.PolicyVersion);
        Assert.Equal("SYNTHETIC-POLICY", inclusive.SourceDocumentId);
        Assert.Equal("fixture", inclusive.SourceSection);
    }

    [Fact]
    public void Clock_rejects_expired_and_nonpositive_policy()
    {
        Assert.Throws<ArgumentException>(() =>
            CalendarRules.Evaluate(
                Today, Today,
                Policy("contact", 2, true, Today.AddDays(-1))));

        Assert.Throws<ArgumentException>(() =>
            CalendarRules.Evaluate(
                Today, Today, Policy("contact", 0, true)));
    }

    [Fact]
    public void Referral_schedule_retains_independent_deadline_bases()
    {
        var snapshot = new CaseSnapshot(
            Case, Array.Empty<CaseEvent>());

        // Synthetic calendar conventions, not production policy.
        var result = CalendarRules.ReferralSchedule(
            snapshot, Today,
            Policy("initial_contact", 2, true),
            Policy("initial_appointment", 7, true),
            Policy("mde_packet", 30, true));

        Assert.Equal(
            new[]
            {
                new DateOnly(2026, 9, 2),
                new DateOnly(2026, 9, 7),
                new DateOnly(2026, 9, 30)
            },
            result.Select(r => r.Due).ToArray());

        Assert.All(result,
            r => Assert.Equal(Case.ReferralDate, r.Anchor));

        Assert.Equal(
            new DateOnly(2026, 10, 15),
            ReferralDeadlines.Day45(snapshot));

        Assert.Throws<ArgumentException>(() =>
            CalendarRules.ReferralSchedule(
                snapshot, Today,
                Policy("wrong_activity", 2, true),
                Policy("initial_appointment", 7, true),
                Policy("mde_packet", 30, true)));
    }

    [Theory]
    [InlineData(1, 1, 14)]
    [InlineData(20, 1, 30)]
    [InlineData(17, 1, 30)]
    public void Dual_clocks_select_earliest_without_erasing_either(
        int nycDay, int stateDay, int expectedDay)
    {
        var result = CalendarRules.ServiceStart(
            new DateOnly(2026, 9, nycDay),
            Policy("nyc_service_start", 14, true),
            new DateOnly(2026, 9, stateDay),
            Policy("state_service_start", 30, true),
            Today);

        Assert.Equal(
            new DateOnly(2026, 9, nycDay).AddDays(13),
            result.NycExpectation.Due);

        Assert.Equal(
            new DateOnly(2026, 9, stateDay).AddDays(29),
            result.StateOutsideLimit.Due);

        Assert.Equal(
            new DateOnly(2026, 9, expectedDay),
            result.EarliestAction);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public void Health_packet_requires_both_signature_and_verification(
        bool signed, bool verified, bool blocked)
    {
        var evidence = new HealthEvidence(
            "AGY-A", Case.Id, "HEALTH-001",
            "BLOB-001", signed, verified);

        var result = EvaluationRules.EvaluateHealthEvidence(
            Case, new[] { evidence }, "OSC-001");

        Assert.Equal(blocked, result.Blocked);
        Assert.Equal(
            blocked ? "OSC-001" : null,
            result.FollowupOwnerId);
    }

    [Fact]
    public void Health_evidence_requires_source_and_case_binding()
    {
        var evidence = new HealthEvidence(
            "AGY-A", Case.Id, "HEALTH-001",
            null, true, true);

        Assert.True(EvaluationRules.EvaluateHealthEvidence(
            Case, new[] { evidence }, "OSC-001").Blocked);

        Assert.True(EvaluationRules.EvaluateHealthEvidence(
            Case, Array.Empty<HealthEvidence>(),
            "OSC-001").Blocked);

        Assert.Throws<ArgumentException>(() =>
            EvaluationRules.EvaluateHealthEvidence(
                Case,
                new[] { evidence with { CaseId = "OTHER" } },
                "OSC-001"));
    }

    private static CaseEvent Contact(
        DateTimeOffset? start,
        DateTimeOffset? end) =>
        new("E01", Case.Id, "contact",
            "OSC-001", null, "live_phone",
            start, end,
            Array.Empty<ConfirmedFact>(),
            null, Now, Now, null, Stamp);

    [Fact]
    public void Billing_requires_exact_verified_interval()
    {
        var end = Now.AddMinutes(7);
        var entry = Contact(Now, end);

        var snapshot = new CaseSnapshot(
            Case, new[] { entry });

        var evidence = new VerifiedIntervalEvidence(
            "AGY-A", Case.Id, entry.Id,
            Now, end, "BLOB-001", true);

        BillingDayDecision Evaluate(
            params VerifiedIntervalEvidence[] items) =>
            BillingHoldRules.Evaluate(
                snapshot, new[] { entry.Id }, items);

        Assert.False(Evaluate(evidence).OnHold);
        Assert.True(Evaluate().OnHold);
        Assert.True(Evaluate(
            evidence with { Verified = false }).OnHold);
        Assert.True(Evaluate(
            evidence with { End = end.AddMinutes(1) }).OnHold);
        Assert.True(Evaluate(
            evidence with { Start = Now.AddMinutes(1) }).OnHold);
        Assert.True(Evaluate(
            evidence with { SourceBlobId = "" }).OnHold);
        Assert.True(Evaluate(
            evidence with { EventId = "OTHER" }).OnHold);

        Assert.Throws<ArgumentException>(() =>
            Evaluate(evidence with { AgencyId = "AGY-B" }));

        Assert.True(BillingHoldRules.Evaluate(
            snapshot, new[] { "UNKNOWN" },
            Array.Empty<VerifiedIntervalEvidence>()).OnHold);
    }

    [Fact]
    public void Billing_rejects_missing_and_nonpositive_intervals()
    {
        var events = new[]
        {
            Contact(null, Now),
            Contact(Now, null),
            Contact(Now, Now),
            Contact(Now, Now.AddMinutes(-1))
        };

        foreach (var entry in events)
        {
            var result = BillingHoldRules.Evaluate(
                new CaseSnapshot(Case, new[] { entry }),
                new[] { entry.Id },
                Array.Empty<VerifiedIntervalEvidence>());

            Assert.Equal(
                "missing_or_invalid_interval",
                Assert.Single(result.Holds).Reason);
        }
    }

    private static ConsentRecord Consent(
        DateTimeOffset? revoked = null) =>
        new(
            "CONSENT-001", Case.Id, "SPEECH",
            "evaluation",
            new[] { "EVALUATOR-001" },
            new[] { "health_report", "child_name" },
            "written",
            "PRN-001",
            Now.AddDays(-1),
            revoked,
            1,
            "BLOB-CONSENT",
            Stamp);

    private static ConsentRequest Request() =>
        new(
            "AGY-A", Case.Id, "SPEECH", "evaluation",
            "EVALUATOR-001", new[] { "health_report" },
            "written", Now);

    private static ConsentEvidence Evidence() =>
        new(
            "AGY-A", Case.Id, "CONSENT-001", 1,
            "BLOB-CONSENT", "PRN-001", true, true);

    [Fact]
    public void Consent_is_explicit_and_service_specific()
    {
        var c = Consent();
        var r = Request();
        var e = Evidence();

        Assert.True(ConsentRules.Evaluate(r, c, e).Allowed);

        var invalid = new[]
        {
            r with { AgencyId = "AGY-B" },
            r with { CaseId = "OTHER" },
            r with { ServiceId = "SPECIAL-INSTRUCTION" },
            r with { Purpose = "billing" },
            r with { Channel = "email" },
            r with { Recipient = "OTHER" },
            r with { Fields = new[] { "other_field" } },
            r with { Fields = Array.Empty<string>() },
            r with { AsOf = Now.AddDays(-2) }
        };

        foreach (var request in invalid)
            Assert.False(
                ConsentRules.Evaluate(request, c, e).Allowed);

        Assert.False(ConsentRules.Evaluate(r, null, e).Allowed);
    }

    [Fact]
    public void Consent_requires_exact_evidence_and_effective_signature()
    {
        var r = Request();
        var c = Consent();
        var e = Evidence();

        var invalid = new[]
        {
            e with { AgencyId = "AGY-B" },
            e with { CaseId = "OTHER" },
            e with { ConsentId = "OTHER" },
            e with { ConsentVersion = 2 },
            e with { SourceBlobId = "OTHER" },
            e with { SignerId = "OTHER" },
            e with { SignatureVerified = false },
            e with { SignerAuthorized = false }
        };

        foreach (var evidence in invalid)
            Assert.False(
                ConsentRules.Evaluate(r, c, evidence).Allowed);

        Assert.False(ConsentRules.Evaluate(r, c, null).Allowed);

        Assert.True(ConsentRules.Evaluate(
            r, Consent(Now.AddSeconds(1)), e).Allowed);

        Assert.False(ConsentRules.Evaluate(
            r, Consent(Now), e).Allowed);

        Assert.True(ConsentRules.Evaluate(
            r with { AsOf = c.SignedAt }, c, e).Allowed);
    }

    [Fact]
    public void Transition_preserves_three_distinct_windows()
    {
        var birth = new DateOnly(2024, 3, 4);
        var birthday = birth.AddYears(3);

        var bands = new[]
        {
            new CpseEligibilityBand(
                new DateWindow(
                    new DateOnly(2024, 1, 1),
                    new DateOnly(2024, 6, 30)),
                new DateWindow(
                    new DateOnly(2027, 1, 1),
                    new DateOnly(2027, 8, 31)))
        };

        var policy = Policy("transition", 1, false);
        var cutoff = birthday.AddDays(-90);

        var result = TransitionRules.Schedule(
            birth, cutoff, Today, policy, bands, 90);

        Assert.Equal(
            new DateOnly(2026, 6, 4),
            result.FederalWindow.Start);

        Assert.Equal(
            birthday.AddDays(-90), result.FederalWindow.End);

        Assert.Equal(
            birthday.AddDays(-120), result.NewYorkGuidanceDate);

        Assert.Equal(
            bands[0].EligibilityDates, result.CpseEligibility);

        Assert.False(result.LateReferral);

        Assert.True(TransitionRules.Schedule(
            birth, cutoff.AddDays(1), Today,
            policy, bands, 90).LateReferral);

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                birth, Today, Today, policy,
                Array.Empty<CpseEligibilityBand>(), 90));

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                birth, Today, Today, policy,
                new[] { bands[0], bands[0] }, 90));
    }

    [Fact]
    public void Transition_opt_out_boundary_is_independent_of_other_work()
    {
        var optOut = new WrittenOptOut(
            "AGY-A", Case.Id, Now, "BLOB-001", true);

        var work = new[]
        {
            new TransitionWork(
                "NOTIFY", TransitionWorkKind.CpseNotification),
            new TransitionWork(
                "FAMILY", TransitionWorkKind.FamilyPlanning)
        };

        var before = TransitionRules.EvaluateNotification(
            Case, Now.AddTicks(-1), new[] { optOut }, work);

        Assert.True(before.NotificationAllowed);
        Assert.Equal(2, before.ContinuingWork.Count);

        var after = TransitionRules.EvaluateNotification(
            Case, Now, new[] { optOut }, work);

        Assert.False(after.NotificationAllowed);
        Assert.Equal("FAMILY",
            Assert.Single(after.ContinuingWork).Id);

        var uncertain = TransitionRules.EvaluateNotification(
            Case, Now,
            new[] { optOut with { WrittenEvidenceVerified = false } },
            work);

        Assert.False(uncertain.NotificationAllowed);
        Assert.Equal("opt_out_evidence_pending", uncertain.Reason);

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.EvaluateNotification(
                Case, Now,
                new[] { optOut with { CaseId = "OTHER" } },
                work));
    }

    [Fact]
    public void Authorization_requires_approved_known_effective_lineage()
    {
        var current = new AuthorizationRecord(
            "AUTH-001", "SPEECH",
            new DateWindow(
                Today.AddDays(-10), Today.AddMonths(3)),
            40, 1, Stamp);

        var request = new ParentSignedChange(
            "AGY-A", "SPEECH", "AUTH-001", 1,
            Now.AddDays(-2), "PRN-001", "SIGNATURE");

        var replacement = new AuthorizationRecord(
            current.Id, current.ServiceId,
            new DateWindow(Today, current.Period.End),
            20, 2, Stamp);

        var approval = new ApprovedAuthorizationChange(
            replacement, Today,
            Now.AddDays(-1), Now,
            "EIOD-001", "APPROVAL", true);

        AuthorizationDecision Evaluate(
            ApprovedAuthorizationChange? item,
            DateOnly date,
            DateTimeOffset known) =>
            AuthorizationRules.Evaluate(
                current, request, item, date, known);

        Assert.Same(current,
            Evaluate(null, Today, Now).Current);

        Assert.Same(current,
            Evaluate(approval, Today.AddDays(-1), Now).Current);

        Assert.Same(current,
            Evaluate(approval, Today, Now.AddTicks(-1)).Current);

        Assert.Same(current,
            Evaluate(
                approval with { ApprovalVerified = false },
                Today, Now).Current);

        Assert.Same(current,
            Evaluate(
                approval with { ApprovalEvidenceBlobId = "" },
                Today, Now).Current);

        Assert.Same(replacement,
            Evaluate(approval, Today, Now).Current);

        Assert.Throws<ArgumentException>(() =>
            Evaluate(
                approval with
                {
                    Replacement = new AuthorizationRecord(
                        "OTHER", "SPEECH",
                        replacement.Period, 20, 2, Stamp)
                },
                Today, Now));

        Assert.Equal(40, current.BalanceUnits);
        Assert.Equal(1, current.Version);
    }

    [Fact]
    public void Domain_rejects_invalid_windows_and_authorization_values()
    {
        Assert.Throws<ArgumentException>(() =>
            new DateWindow(Today, Today.AddDays(-1)));

        var window = new DateWindow(Today, Today.AddDays(1));

        Assert.True(window.Contains(Today));
        Assert.True(window.Contains(Today.AddDays(1)));
        Assert.False(window.Contains(Today.AddDays(2)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AuthorizationRecord(
                "A", "S", window, -1, 1, Stamp));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AuthorizationRecord(
                "A", "S", window, 1, 0, Stamp));
    }
}
