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
    public void Evaluation_responsibility_requires_unique_eligible_owner()
    {
        var missing = Array.Empty<HealthEvidence>();

        var unassigned = EvaluationRules
            .EvaluateHealthEvidenceForAssignment(
                Case, missing, Array.Empty<string>());

        Assert.True(unassigned.Blocked);
        Assert.Null(unassigned.FollowupOwnerId);

        var unique = EvaluationRules
            .EvaluateHealthEvidenceForAssignment(
                Case, missing, new[] { "EVAL-001", "EVAL-001" });

        Assert.True(unique.Blocked);
        Assert.Equal("EVAL-001", unique.FollowupOwnerId);

        var ambiguous = EvaluationRules
            .EvaluateHealthEvidenceForAssignment(
                Case, missing, new[] { "EVAL-001", "EVAL-002" });

        Assert.True(ambiguous.Blocked);
        Assert.Null(ambiguous.FollowupOwnerId);

        Assert.Throws<ArgumentException>(() =>
            EvaluationRules.EvaluateHealthEvidenceForAssignment(
                Case, missing, new[] { "" }));

        var evidence = new HealthEvidence(
            "AGY-A", Case.Id, "HEALTH-001",
            "BLOB-001", true, true);

        var verified = EvaluationRules
            .EvaluateHealthEvidenceForAssignment(
                Case, new[] { evidence },
                Array.Empty<string>());

        Assert.False(verified.Blocked);
        Assert.Null(verified.FollowupOwnerId);

        Assert.Throws<ArgumentException>(() =>
            EvaluationRules.EvaluateHealthEvidenceForAssignment(
                Case,
                new[] { evidence with { CaseId = "OTHER" } },
                new[] { "EVAL-001" }));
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
    public void Billing_interval_requires_matching_case_and_valid_bounds()
    {
        var end = Now.AddMinutes(5);
        var entry = Contact(Now, end);

        var snapshot = new CaseSnapshot(
            Case, new[] { entry });

        var evidence = new VerifiedIntervalEvidence(
            "AGY-A", Case.Id, entry.Id,
            Now, end, "BLOB-001", true);

        Assert.Throws<ArgumentException>(() =>
            BillingHoldRules.Evaluate(
                snapshot,
                new[] { entry.Id },
                new[] { evidence with { CaseId = "OTHER" } }));

        var valid = BillingHoldRules.Evaluate(
            snapshot,
            new[] { entry.Id },
            new[] { evidence });

        Assert.Empty(valid.Holds);
        Assert.False(valid.OnHold);

        var empty = BillingHoldRules.Evaluate(
            snapshot,
            Array.Empty<string>(),
            Array.Empty<VerifiedIntervalEvidence>());

        Assert.Empty(empty.Holds);
        Assert.False(empty.OnHold);

        var zero = Contact(Now, Now);

        var zeroEvidence = evidence with
        {
            End = Now
        };

        var invalid = BillingHoldRules.Evaluate(
            new CaseSnapshot(Case, new[] { zero }),
            new[] { zero.Id },
            new[] { zeroEvidence });

        Assert.True(invalid.OnHold);

        Assert.Equal(
            "missing_or_invalid_interval",
            Assert.Single(invalid.Holds).Reason);

        var mixed = BillingHoldRules.Evaluate(
            snapshot,
            new[] { "UNKNOWN", entry.Id },
            new[] { evidence });

        Assert.True(mixed.OnHold);
        Assert.Equal("UNKNOWN", Assert.Single(mixed.Holds).EventId);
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

        PolicyRule TransitionPolicy(
            IEnumerable<CpseEligibilityBand> entries,
            int lateDays = 90,
            RecordStamp? stamp = null)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    late_referral_days_before_birthday = lateDays,
                    cpse_eligibility_bands = entries.Select(b => new
                    {
                        birth_start = b.BirthDates.Start,
                        birth_end = b.BirthDates.End,
                        eligibility_start = b.EligibilityDates.Start,
                        eligibility_end = b.EligibilityDates.End
                    }).ToArray()
                });

            return new PolicyRule(
                "POL-TRANSITION",
                "SYNTHETIC",
                "transition",
                "SYNTHETIC-TRANSITION-POLICY",
                "fixture",
                new DateOnly(2026, 1, 1),
                null,
                json,
                1,
                stamp ?? Stamp);
        }

        CaseRecord ReferralOn(DateOnly day) =>
            new(
                Case.Id, Case.ChildId, Case.EiNumber, day,
                Case.AssignedCoordinatorId, Case.Status, Stamp);

        var policy = TransitionPolicy(bands);
        var cutoff = birthday.AddDays(-90);

        var result = TransitionRules.Schedule(
            ReferralOn(cutoff), birth, Today, policy);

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
            ReferralOn(cutoff.AddDays(1)),
            birth, Today, policy).LateReferral);

        Assert.Equal("POL-TRANSITION", result.PolicyId);
        Assert.Equal(1, result.PolicyVersion);
        Assert.Equal(
            "SYNTHETIC-TRANSITION-POLICY",
            result.SourceDocumentId);

        Assert.Equal("fixture", result.SourceSection);

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                ReferralOn(Today), birth, Today,
                TransitionPolicy(
                    Array.Empty<CpseEligibilityBand>())));

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                ReferralOn(Today), birth, Today,
                TransitionPolicy(
                    new[] { bands[0], bands[0] })));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TransitionRules.Schedule(
                ReferralOn(Today), birth, Today,
                TransitionPolicy(bands, 0)));

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                ReferralOn(Today), birth, Today,
                TransitionPolicy(
                    bands,
                    stamp: new RecordStamp(
                        "OTHER-AGENCY", Now, "OSC-001"))));

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                ReferralOn(Today), birth,
                new DateOnly(2025, 12, 31), policy));

        Assert.Throws<ArgumentException>(() =>
            TransitionRules.Schedule(
                ReferralOn(Today), birth, Today,
                Policy("wrong_activity", 1, false)));
    }

    private static TransitionSchedule SplitSchedule(
        DateOnly birth, int daysBeforeBirthday, DateOnly eligibility, string lateEligibility)
    {
        var policy = new PolicyRule("POL-SPLIT", "SYNTHETIC", "transition", "SYNTHETIC", "fixture",
            new DateOnly(2026, 1, 1), null,
            $$"""
            {"late_referral_days_before_birthday":45{{lateEligibility}},"cpse_eligibility_bands":[
              {"birth_start":"2023-07-01","birth_end":"2024-12-31",
               "eligibility_start":"{{eligibility:yyyy-MM-dd}}","eligibility_end":"2028-01-01"}]}
            """, 1, Stamp);
        var record = new CaseRecord(Case.Id, Case.ChildId, Case.EiNumber,
            birth.AddYears(3).AddDays(-daysBeforeBirthday),
            Case.AssignedCoordinatorId, Case.Status, Stamp);
        return TransitionRules.Schedule(record, birth, Today, policy);
    }

    [Theory]
    [InlineData(44, true, false)]
    [InlineData(45, false, true)]
    [InlineData(89, false, true)]
    [InlineData(90, false, false)]
    public void Late_referral_and_late_eligibility_are_separate_windows(
        int daysBeforeBirthday, bool lateReferral, bool lateEligibility)
    {
        var birth = new DateOnly(2024, 3, 4);
        var split = SplitSchedule(birth, daysBeforeBirthday, new DateOnly(2027, 1, 2),
            ",\"late_eligibility_days_before_birthday\":90");
        Assert.Equal(lateReferral, split.LateReferral);
        Assert.Equal(lateEligibility, split.LateEligibility);
        Assert.Equal(new DateOnly(2026, 12, 4), split.LateEligibilityCutoff);

        // Policies without the second window keep their single cutoff.
        var single = SplitSchedule(birth, daysBeforeBirthday, new DateOnly(2027, 1, 2), "");
        Assert.Equal(lateReferral, single.LateReferral);
        Assert.False(single.LateEligibility);
        Assert.Null(single.LateEligibilityCutoff);
    }

    [Theory]
    [InlineData(44)]
    [InlineData(45)]
    public void Late_eligibility_window_must_be_wider_than_late_referral(int days) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SplitSchedule(
            new DateOnly(2024, 3, 4), 100, new DateOnly(2027, 1, 2),
            $",\"late_eligibility_days_before_birthday\":{days}"));

    [Fact]
    public void Notification_deadline_is_the_earlier_ninety_day_limit()
    {
        Assert.Equal(new DateOnly(2026, 10, 4), SplitSchedule(
            new DateOnly(2024, 3, 4), 200, new DateOnly(2027, 1, 2), "").NotificationDeadline);
        Assert.Equal(new DateOnly(2026, 12, 4), SplitSchedule(
            new DateOnly(2024, 3, 4), 200, new DateOnly(2027, 7, 1), "").NotificationDeadline);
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
            Now.AddDays(-2), "PRN-001", "SIGNATURE",
            "1x weekly", true, true);

        var replacement = new AuthorizationRecord(
            current.Id, current.ServiceId,
            new DateWindow(Today, current.Period.End),
            20, 2, Stamp);

        var approval = new ApprovedAuthorizationChange(
            replacement, Today,
            Now.AddDays(-1), Now,
            "EIOD-001", "APPROVAL", true, request);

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

        Assert.Equal(
            "approved_change_effective",
            Evaluate(approval, Today, Now).Reason);

        Assert.Equal(
            "awaiting_approved_change",
            Evaluate(null, Today, Now).Reason);

        Assert.Equal(
            "change_not_yet_effective",
            Evaluate(
                approval, Today.AddDays(-1), Now).Reason);

        Assert.Equal(
            "approval_not_yet_known",
            Evaluate(
                approval, Today, Now.AddTicks(-1)).Reason);

        Assert.Equal(
            "approval_evidence_invalid",
            Evaluate(
                approval with { ApprovalVerified = false },
                Today, Now).Reason);

        foreach (var invalid in new[]
        {
            request with { SignatureVerified = false },
            request with { SignerAuthorized = false },
            request with { RequestedFrequency = "" },
            request with { SignerId = "" },
            request with { EvidenceBlobId = "" },
            request with { SignedAt = Now.AddSeconds(1) }
        })
        {
            var result = AuthorizationRules.Evaluate(
                current, invalid, approval, Today, Now);

            Assert.Same(current, result.Current);
            Assert.False(result.ChangeEffective);
            Assert.Equal(
                "signature_evidence_pending", result.Reason);
        }

        var wrongRequest = Evaluate(
            approval with
            {
                SignedRequest = request with
                {
                    RequestedFrequency = "3x weekly"
                }
            },
            Today, Now);

        Assert.Same(current, wrongRequest.Current);
        Assert.False(wrongRequest.ChangeEffective);
        Assert.Equal(
            "approval_request_mismatch", wrongRequest.Reason);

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
    public void Consent_decisions_preserve_stable_reasons()
    {
        var request = Request();
        var consent = Consent();
        var evidence = Evidence();

        Assert.Equal(
            "explicit_verified_consent",
            ConsentRules.Evaluate(
                request, consent, evidence).Reason);

        Assert.Equal(
            "explicit_fields_required",
            ConsentRules.Evaluate(
                request with { Fields = Array.Empty<string>() },
                consent, evidence).Reason);

        Assert.Equal(
            "explicit_fields_required",
            ConsentRules.Evaluate(
                request with { Fields = new[] { " " } },
                consent, evidence).Reason);

        Assert.Equal(
            "no_consent",
            ConsentRules.Evaluate(
                request, null, evidence).Reason);

        Assert.Equal(
            "scope_mismatch",
            ConsentRules.Evaluate(
                request with { ServiceId = "OTHER" },
                consent, evidence).Reason);

        Assert.Equal(
            "not_yet_signed",
            ConsentRules.Evaluate(
                request with { AsOf = Now.AddDays(-3) },
                consent, evidence).Reason);

        Assert.Equal(
            "revoked",
            ConsentRules.Evaluate(
                request, Consent(Now), evidence).Reason);

        Assert.Equal(
            "consent_evidence_not_verified",
            ConsentRules.Evaluate(
                request, consent, null).Reason);
    }

    [Fact]
    public void Billing_hold_results_preserve_specific_reasons()
    {
        var end = Now.AddMinutes(5);
        var entry = Contact(Now, end);

        var snapshot = new CaseSnapshot(
            Case, new[] { entry });

        var missing = BillingHoldRules.Evaluate(
            snapshot,
            new[] { "UNKNOWN" },
            Array.Empty<VerifiedIntervalEvidence>());

        Assert.Equal(
            "unknown_event",
            Assert.Single(missing.Holds).Reason);

        var unverified = BillingHoldRules.Evaluate(
            snapshot,
            new[] { entry.Id, entry.Id },
            Array.Empty<VerifiedIntervalEvidence>());

        var hold = Assert.Single(unverified.Holds);

        Assert.Equal(entry.Id, hold.EventId);
        Assert.Equal("interval_not_verified", hold.Reason);
        Assert.True(unverified.OnHold);
    }

    [Fact]
    public void Transition_without_opt_out_preserves_all_work()
    {
        var work = new[]
        {
            new TransitionWork(
                "NOTIFY", TransitionWorkKind.CpseNotification),
            new TransitionWork(
                "FAMILY", TransitionWorkKind.FamilyPlanning)
        };

        var result = TransitionRules.EvaluateNotification(
            Case, Now, Array.Empty<WrittenOptOut>(), work);

        Assert.True(result.NotificationAllowed);
        Assert.Equal("no_effective_opt_out", result.Reason);
        Assert.Empty(result.BlockedWork);
        Assert.Equal(work, result.ContinuingWork.ToArray());
    }

    [Fact]
    public void Health_evidence_decision_reports_exact_reason()
    {
        var evidence = new HealthEvidence(
            "AGY-A", Case.Id, "HEALTH", "BLOB", true, true);

        var accepted = EvaluationRules.EvaluateHealthEvidence(
            Case, new[] { evidence }, "OSC-001");

        Assert.False(accepted.Blocked);
        Assert.Null(accepted.Reason);
        Assert.Null(accepted.FollowupOwnerId);

        var missingId = EvaluationRules.EvaluateHealthEvidence(
            Case,
            new[] { evidence with { EvidenceId = "" } },
            "OSC-001");

        Assert.True(missingId.Blocked);
        Assert.Equal(
            "missing_signed_health_evidence", missingId.Reason);
        Assert.Equal("OSC-001", missingId.FollowupOwnerId);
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
