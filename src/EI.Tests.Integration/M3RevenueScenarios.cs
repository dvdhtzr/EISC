using System.Globalization;
using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Integration;

public sealed partial class M3RevenueScenarios
{
    private static DateTimeOffset At(string text) =>
        DateTimeOffset.Parse(
            text, CultureInfo.InvariantCulture);

    private static DateTimeOffset ReviewTime =>
        At("2026-10-27T12:10:00Z");

    private static RevenueLine NewLine(
        BillingDayCalculation? calculation = null)
    {
        var c = calculation ??
            M3BillingScenarios.GoldenCalculation();

        var stamp = new RecordStamp(
            c.AgencyId, c.KnownAsOf, "BILLER-001");

        var service = new ServiceRecord(
            "SVC-SC-001",
            "IFSP-001",
            "service_coordination",
            "as authorized",
            15,
            "coordination",
            "agency",
            "AUTH-SC-001",
            stamp);

        var authorization = new AuthorizationRecord(
            "AUTH-SC-001",
            service.Id,
            new DateWindow(
                new DateOnly(2026, 10, 12),
                new DateOnly(2027, 1, 31)),
            40, 1, stamp);

        return RevenueLine.Create(
            "L01", c,
            new RevenueServiceBinding(c.CaseId, service, 1),
            authorization, stamp);
    }

    private static RevenueEligibility Review(
        RevenueLine line,
        DateTimeOffset? at = null) =>
        new(
            line.Scope,
            line.Authorization,
            40,
            "SYNTHETIC-ELIGIBILITY",
            true, true, true, true,
            at ?? ReviewTime);

    private static RevenueSubmissionRequest SubmissionFor(
        RevenueLine line) =>
        new(
            line.Scope,
            "SYNTHETIC-SUBMISSION",
            "SUBMISSION-KEY",
            "SYNTHETIC-SUBMISSION-EVIDENCE",
            true,
            At("2026-10-27T13:00:00Z"),
            At("2026-10-27T13:00:00Z"));

    private static RevenueLine Released()
    {
        var line = NewLine();

        line = line.Validate(Review(line));

        return line.Release(
            Review(line, ReviewTime.AddMinutes(1)));
    }

    private static RevenueLine Submitted()
    {
        var line = Released();

        return line.Submit(
            SubmissionFor(line),
            Review(line, ReviewTime.AddMinutes(2)));
    }

    private static RevenuePaymentRequest PaymentFor(
        RevenueLine line,
        decimal amount = 38.18m) =>
        new(
            line.Scope,
            line.Submission!.Request.SubmissionId,
            "SYNTHETIC-REMITTANCE",
            "PAYMENT-KEY",
            amount,
            "SYNTHETIC-PAYMENT-EVIDENCE",
            true,
            At("2026-10-27T14:00:00Z"),
            At("2026-10-27T14:00:00Z"));

    private static RevenueLine Paid()
    {
        var line = Submitted();

        return line.PostPayment(
            PaymentFor(line)).Line;
    }

    private static SignedBillingCorrection CorrectionFor(
        RevenueLine line,
        out string correctedKind)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(
                AppContext.BaseDirectory,
                "acceptance",
                "EI_Synthetic_Cases.json")));

        var s = document.RootElement
            .GetProperty("m3_scenarios")
            .GetProperty("T06");

        string Text(string name) =>
            s.GetProperty(name).GetString()!;

        correctedKind = Text("corrected_kind");

        return new SignedBillingCorrection(
            line.Scope,
            Text("previous_event_id"),
            Text("corrected_event_id"),
            Text("signer_id"),
            Text("evidence_id"),
            s.GetProperty("signature_verified").GetBoolean(),
            s.GetProperty("signer_authorized").GetBoolean(),
            At(Text("signed_at")),
            At(Text("known_at")));
    }

    [Fact]
    public void Complete_financial_lifecycle()
    {
        var original = NewLine();
        Assert.Equal(RevenueState.Calculated, original.State);

        var validated = original.Validate(Review(original));

        Assert.Equal(
            RevenueState.Validated, validated.State);

        Assert.Equal(RevenueState.Calculated, original.State);

        var released = validated.Release(
            Review(validated, ReviewTime.AddMinutes(1)));

        Assert.Equal(RevenueState.Released, released.State);

        var submitted = released.Submit(
            SubmissionFor(released),
            Review(released, ReviewTime.AddMinutes(2)));

        Assert.Equal(
            RevenueState.Submitted, submitted.State);

        Assert.Equal(2, submitted.Submission!.Units);
        Assert.Equal(38.18m, submitted.Submission.Amount);
        Assert.Equal(
            38, submitted.Submission.ProposedRemainingUnits);

        var payment = submitted.PostPayment(
            PaymentFor(submitted));

        Assert.Equal(PaymentOutcome.Applied, payment.Outcome);
        Assert.Equal(0m, submitted.PaidAmount);
        Assert.Empty(submitted.Payments);

        Assert.Equal(
            RevenueState.RemittanceRecorded,
            payment.Line.State);

        Assert.Equal(38.18m, payment.Line.PaidAmount);

        var reconciled = payment.Line.Reconcile(
            At("2026-10-27T15:00:00Z"));

        Assert.Equal(
            RevenueState.Reconciled, reconciled.State);

        Assert.Equal<decimal?>(
            0m, reconciled.ReconciliationDifference);

        Assert.Equal(6, reconciled.Revision);
    }

    [Theory]
    [InlineData("credentials", "credential_gap")]
    [InlineData("duplicates", "duplicate_suspicion")]
    [InlineData("timing", "timing_conflict")]
    [InlineData("evidence", "eligibility_evidence_missing")]
    [InlineData("balance", "authorization_balance_insufficient")]
    public void Eligibility_failures_hold(
        string failure,
        string expected)
    {
        var line = NewLine();
        var review = Review(line);

        review = failure switch
        {
            "credentials" => review with
            {
                CredentialsVerified = false
            },
            "duplicates" => review with
            {
                DuplicateClear = false
            },
            "timing" => review with
            {
                TimingClear = false
            },
            "evidence" => review with
            {
                EvidenceVerified = false
            },
            "balance" => review with
            {
                AvailableUnits = 1
            },
            _ => throw new ArgumentException()
        };

        var held = line.Validate(review);

        Assert.Equal(RevenueState.Held, held.State);
        Assert.Contains(expected, held.HoldReasons);
        Assert.Null(held.Submission);
    }

    [Fact]
    public void Missing_billing_authority_holds_and_names_each_gap()
    {
        var line = NewLine();
        var review = Review(line) with
        {
            AuthorityHolds = ["billing_enrollment_required", "rendering_enrollment_required"]
        };

        var held = line.Validate(review);

        Assert.Equal(RevenueState.Held, held.State);
        Assert.Equal(
            ["billing_enrollment_required", "rendering_enrollment_required"],
            held.HoldReasons);
        Assert.Equal(RevenueState.Held, line.Validate(review).Release(review).State);
        Assert.Equal(RevenueState.Validated, line.Validate(review with { AuthorityHolds = [] }).State);
    }

    [Fact]
    public void Separate_checks_replace_the_credential_answer_and_name_each_gap()
    {
        var line = NewLine();
        var review = Review(line) with
        {
            CredentialsVerified = false,
            CheckHolds = ["order_check_failed", "notes_check_required", "filing_limit_passed"]
        };

        var held = line.Validate(review);

        Assert.Equal(RevenueState.Held, held.State);
        Assert.Equal(["order_check_failed", "notes_check_required", "filing_limit_passed"], held.HoldReasons);
        Assert.Equal(RevenueState.Validated, line.Validate(review with { CheckHolds = [] }).State);
        Assert.Contains("credential_gap", line.Validate(review with { CheckHolds = null }).HoldReasons);
    }

    [Fact]
    public void Wrong_authorization_version_holds()
    {
        var line = NewLine();
        var original = line.Authorization;

        var replacement = new AuthorizationRecord(
            original.Id,
            original.ServiceId,
            original.Period,
            original.BalanceUnits,
            original.Version + 1,
            original.Stamp);

        var held = line.Validate(Review(line) with
        {
            Authorization = replacement
        });

        Assert.Equal(RevenueState.Held, held.State);
        Assert.Contains(
            "authorization_mismatch", held.HoldReasons);
    }

    [Fact]
    public void Expired_authorization_holds()
    {
        var line = NewLine();
        var a = line.Authorization;

        var expired = new AuthorizationRecord(
            a.Id,
            a.ServiceId,
            new DateWindow(
                new DateOnly(2026, 10, 12),
                new DateOnly(2026, 10, 20)),
            a.BalanceUnits,
            a.Version,
            a.Stamp);

        var candidate = RevenueLine.Create(
            line.Id, line.Calculation,
            line.Binding, expired, line.Stamp);

        var held = candidate.Validate(Review(candidate));

        Assert.Contains(
            "authorization_mismatch", held.HoldReasons);
    }

    [Fact]
    public void Release_requires_fresh_eligibility()
    {
        var line = NewLine();

        var held = line.Validate(Review(line) with
        {
            CredentialsVerified = false
        });

        var stillHeld = held.Release(Review(held) with
        {
            CredentialsVerified = false
        });

        Assert.Equal(RevenueState.Held, stillHeld.State);

        var released = stillHeld.Release(
            Review(stillHeld, ReviewTime.AddMinutes(1)));

        Assert.Equal(RevenueState.Released, released.State);
        Assert.Empty(released.HoldReasons);
    }

    [Fact]
    public void Manual_hold_preserves_original_state()
    {
        var released = Released();

        var held = released.Hold(
            "supervisor_review",
            ReviewTime.AddMinutes(2));

        Assert.Equal(RevenueState.Released, released.State);
        Assert.Equal(RevenueState.Held, held.State);

        Assert.Contains(
            "supervisor_review", held.HoldReasons);
    }

    [Fact]
    public void Submission_rechecks_available_balance()
    {
        var released = Released();

        var held = released.Submit(
            SubmissionFor(released),
            Review(released, ReviewTime.AddMinutes(2)) with
            {
                AvailableUnits = 1
            });

        Assert.Equal(RevenueState.Held, held.State);
        Assert.Null(held.Submission);

        Assert.Contains(
            "authorization_balance_insufficient",
            held.HoldReasons);
    }

    [Fact]
    public void Unapproved_submission_is_not_recorded()
    {
        var released = Released();

        var held = released.Submit(
            SubmissionFor(released) with
            {
                ApprovalVerified = false
            },
            Review(released, ReviewTime.AddMinutes(2)));

        Assert.Equal(RevenueState.Held, held.State);
        Assert.Null(held.Submission);

        Assert.Contains(
            "submission_approval_missing", held.HoldReasons);
    }

    [Fact]
    public void Invalid_state_transitions_fail_closed()
    {
        var calculated = NewLine();

        Assert.Throws<InvalidOperationException>(() =>
            calculated.Release(Review(calculated)));

        Assert.Throws<InvalidOperationException>(() =>
            calculated.Submit(
                SubmissionFor(calculated),
                Review(calculated)));

        Assert.Throws<InvalidOperationException>(() =>
            calculated.Reconcile(ReviewTime));

        var submitted = Submitted();

        Assert.Throws<InvalidOperationException>(() =>
            submitted.Hold(
                "retroactive_hold",
                submitted.LastKnownAt));

        Assert.Throws<InvalidOperationException>(() =>
            submitted.Validate(
                Review(submitted, submitted.LastKnownAt)));
    }

    [Fact]
    public void Cross_case_operations_are_rejected()
    {
        var line = NewLine();

        Assert.Throws<ArgumentException>(() =>
            line.Validate(Review(line) with
            {
                Scope = line.Scope with
                {
                    CaseId = "OTHER-CASE"
                }
            }));
    }

    [Fact]
    public void Submission_replay_has_no_additional_effect()
    {
        var line = Submitted();

        var replay = line.Submit(
            line.Submission!.Request,
            Review(line, line.LastKnownAt));

        Assert.Same(line, replay);
        Assert.Equal(line.Revision, replay.Revision);
    }

    [Fact]
    public void Conflicting_submission_is_rejected()
    {
        var line = Submitted();

        Assert.Throws<InvalidOperationException>(() =>
            line.Submit(
                line.Submission!.Request with
                {
                    SubmissionId = "OTHER-SUBMISSION"
                },
                Review(line, line.LastKnownAt)));
    }

    [Fact]
    public void Payment_retransmission_posts_exactly_once()
    {
        var original = Submitted();
        var request = PaymentFor(original);

        var first = original.PostPayment(request);

        Assert.Equal(PaymentOutcome.Applied, first.Outcome);

        var replay = first.Line.PostPayment(request);

        Assert.Equal(PaymentOutcome.Replay, replay.Outcome);
        Assert.Same(first.Line, replay.Line);
        Assert.Single(replay.Line.Payments);
        Assert.Equal(38.18m, replay.Line.PaidAmount);
    }

    [Fact]
    public void Same_remittance_with_new_key_is_not_reposted()
    {
        var line = Paid();

        var replay = line.PostPayment(
            line.Payments.Single() with
            {
                IdempotencyKey = "SECOND-KEY"
            });

        Assert.Equal(PaymentOutcome.Replay, replay.Outcome);
        Assert.Single(replay.Line.Payments);
        Assert.Equal(38.18m, replay.Line.PaidAmount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Conflicting_payment_identity_requires_review(
        bool changeIdentity)
    {
        var line = Paid();
        var previous = line.Payments.Single();

        var conflict = changeIdentity
            ? previous with
            {
                RemittanceId = "DIFFERENT-REMITTANCE"
            }
            : previous with
            {
                Amount = 19.09m
            };

        var result = line.PostPayment(conflict);

        Assert.Equal(
            PaymentOutcome.ReviewRequired, result.Outcome);

        Assert.Equal(
            "conflicting_payment_retransmission",
            result.Reason);

        Assert.Same(line, result.Line);
        Assert.Single(result.Line.Payments);
        Assert.Equal(38.18m, result.Line.PaidAmount);
    }

    [Fact]
    public void Payment_requires_matching_submission()
    {
        var line = Submitted();

        var result = line.PostPayment(PaymentFor(line) with
        {
            SubmissionId = "WRONG-SUBMISSION"
        });

        Assert.Equal(
            PaymentOutcome.ReviewRequired, result.Outcome);

        Assert.Equal("payment_submission_mismatch", result.Reason);
        Assert.Empty(result.Line.Payments);
    }

    [Fact]
    public void Unverified_payment_has_no_financial_effect()
    {
        var line = Submitted();

        var result = line.PostPayment(PaymentFor(line) with
        {
            EvidenceVerified = false
        });

        Assert.Equal(
            PaymentOutcome.ReviewRequired, result.Outcome);

        Assert.Equal("payment_evidence_missing", result.Reason);
        Assert.Equal(0m, result.Line.PaidAmount);
    }

    [Fact]
    public void Negative_payment_cannot_reverse_history()
    {
        var line = Submitted();

        var result = line.PostPayment(
            PaymentFor(line, -19.09m));

        Assert.Equal(
            PaymentOutcome.ReviewRequired, result.Outcome);

        Assert.Equal("payment_amount_invalid", result.Reason);
        Assert.Empty(result.Line.Payments);
    }

    [Fact]
    public void Partial_payment_requires_reconciliation_review()
    {
        var line = Submitted();

        var payment = line.PostPayment(
            PaymentFor(line, 19.09m));

        var reconciled = payment.Line.Reconcile(
            At("2026-10-27T15:00:00Z"));

        Assert.Equal(
            RevenueState.ReconciliationReview,
            reconciled.State);

        Assert.Equal<decimal?>(
            19.09m, reconciled.ReconciliationDifference);

        Assert.Equal(19.09m, reconciled.PaidAmount);
    }

    [Fact]
    public void Distinct_remittances_can_complete_payment()
    {
        var line = Submitted();

        var first = line.PostPayment(
            PaymentFor(line, 19.09m)).Line;

        var second = first.PostPayment(
            PaymentFor(line, 19.09m) with
            {
                RemittanceId = "REMITTANCE-2",
                IdempotencyKey = "PAYMENT-KEY-2",
                EffectiveAt = At("2026-10-27T15:00:00Z"),
                KnownAt = At("2026-10-27T15:00:00Z")
            });

        Assert.Equal(
            PaymentOutcome.Applied, second.Outcome);

        Assert.Equal(2, second.Line.Payments.Count);
        Assert.Equal(38.18m, second.Line.PaidAmount);

        var reconciled = second.Line.Reconcile(
            At("2026-10-27T16:00:00Z"));

        Assert.Equal(
            RevenueState.Reconciled, reconciled.State);
    }

    [Fact]
    public void Overpayment_is_recorded_without_auto_reversal()
    {
        var line = Submitted();

        var payment = line.PostPayment(
            PaymentFor(line, 50m));

        var review = payment.Line.Reconcile(
            At("2026-10-27T15:00:00Z"));

        Assert.Equal(
            RevenueState.ReconciliationReview, review.State);

        Assert.Equal(50m, review.PaidAmount);
        Assert.Single(review.Payments);

        Assert.Equal<decimal?>(
            -11.82m, review.ReconciliationDifference);
    }

    [Fact]
    public void T06_signed_correction_preserves_paid_history()
    {
        var original = Paid();

        var evidence = CorrectionFor(
            original, out var correctedKind);

        var calculation =
            M3BillingScenarios.CorrectedCalculation(
                evidence, correctedKind);

        Assert.False(calculation.OnHold);
        Assert.Equal(9m, calculation.CountedMinutes);
        Assert.Equal<int?>(1, calculation.Units);
        Assert.Equal<decimal?>(19.09m, calculation.Amount);

        var correction = original.CreateCorrection(
            "L01-CORRECTION",
            calculation,
            evidence,
            new RecordStamp(
                original.Scope.AgencyId,
                evidence.KnownAt,
                "BILLER-001"));

        Assert.Equal(
            RevenueState.CorrectionReview, correction.State);

        Assert.Equal(original.Id, correction.PreviousLineId);
        Assert.Equal(38.18m, original.Submission!.Amount);
        Assert.Equal(38.18m, original.PaidAmount);
        Assert.Single(original.Payments);

        Assert.Equal(19.09m, correction.Correction!.CorrectedAmount);
        Assert.Equal<decimal?>(
            38.18m, correction.Correction.OriginalPaidAmount);

        Assert.Equal(
            19.09m, correction.Correction.SubmittedDifference);

        Assert.Equal<decimal?>(
            19.09m, correction.Correction.PaidDifference);

        Assert.Null(correction.Submission);
        Assert.Empty(correction.Payments);
        Assert.Equal(0m, correction.PaidAmount);
        Assert.Same(evidence, correction.Correction.Evidence);

        Assert.Throws<InvalidOperationException>(() =>
            correction.Release(
                Review(correction, correction.LastKnownAt)));
    }

    [Fact]
    public void Unverified_correction_cannot_change_history()
    {
        var original = Paid();

        var evidence = CorrectionFor(
            original, out var correctedKind);

        var calculation =
            M3BillingScenarios.CorrectedCalculation(
                evidence, correctedKind);

        Assert.Throws<InvalidOperationException>(() =>
            original.CreateCorrection(
                "L01-CORRECTION",
                calculation,
                evidence with
                {
                    SignatureVerified = false
                },
                new RecordStamp(
                    original.Scope.AgencyId,
                    evidence.KnownAt,
                    "BILLER-001")));

        Assert.Equal(38.18m, original.PaidAmount);
        Assert.Single(original.Payments);
    }

    [Fact]
    public void Correction_requires_actual_event_lineage()
    {
        var original = Paid();

        var evidence = CorrectionFor(
            original, out var correctedKind);

        var calculation =
            M3BillingScenarios.CorrectedCalculation(
                evidence, correctedKind);

        Assert.Throws<InvalidOperationException>(() =>
            original.CreateCorrection(
                "L01-CORRECTION",
                calculation,
                evidence with
                {
                    PreviousEventId = "E01"
                },
                new RecordStamp(
                    original.Scope.AgencyId,
                    evidence.KnownAt,
                    "BILLER-001")));

        Assert.Equal(38.18m, original.PaidAmount);
    }

    [Fact]
    public void Submitted_unpaid_correction_preserves_submission()
    {
        var original = Submitted();

        var evidence = CorrectionFor(
            original, out var correctedKind);

        var calculation =
            M3BillingScenarios.CorrectedCalculation(
                evidence, correctedKind);

        var correction = original.CreateCorrection(
            "L01-CORRECTION",
            calculation,
            evidence,
            new RecordStamp(
                original.Scope.AgencyId,
                evidence.KnownAt,
                "BILLER-001"));

        Assert.Equal(38.18m, original.Submission!.Amount);
        Assert.Empty(original.Payments);

        Assert.Equal(
            19.09m, correction.Correction!.SubmittedDifference);

        Assert.Null(correction.Correction.PaidDifference);
        Assert.Null(correction.Submission);
    }

    [Fact]
    public void Backdated_transition_is_rejected()
    {
        var line = Released();

        Assert.Throws<InvalidOperationException>(() =>
            line.Hold(
                "backdated",
                line.LastKnownAt.AddSeconds(-1)));
    }

    // M3.4 defensive revenue contracts.
    // Every negative scenario changes one binding or invariant.

    private static AuthorizationRecord ChangedAuthorization(
        AuthorizationRecord a,
        string? id = null,
        string? service = null,
        DateWindow? period = null,
        int? version = null,
        RecordStamp? stamp = null) =>
        new(
            id ?? a.Id,
            service ?? a.ServiceId,
            period ?? a.Period,
            a.BalanceUnits,
            version ?? a.Version,
            stamp ?? a.Stamp);

    private static ServiceRecord ChangedService(
        ServiceRecord s,
        string? discipline = null,
        string? authorization = null,
        RecordStamp? stamp = null) =>
        new(
            s.Id, s.PlanId,
            discipline ?? s.Discipline,
            s.Frequency, s.DurationMinutes,
            s.Mode, s.Location,
            authorization ?? s.AuthorizationId,
            stamp ?? s.Stamp);

    private static PolicyRule ChangedVersion(PolicyRule p) =>
        new(
            p.Id, p.Jurisdiction, p.Activity,
            p.SourceDocumentId, p.Section,
            p.EffectiveFrom, p.EffectiveTo,
            p.RuleJson, p.Version + 1, p.Stamp);

    private static RecordStamp ForeignStamp(RecordStamp s) =>
        new("OTHER-AGENCY", s.CreatedAt, s.CreatedBy);

    [Theory]
    [InlineData("id")]
    [InlineData("calculation")]
    [InlineData("binding")]
    [InlineData("service")]
    [InlineData("authorization")]
    [InlineData("stamp")]
    public void Revenue_creation_requires_complete_inputs(
        string missing)
    {
        var line = NewLine();

        if (missing == "id")
        {
            Assert.Throws<ArgumentException>(() =>
                RevenueLine.Create(
                    " ", line.Calculation, line.Binding,
                    line.Authorization, line.Stamp));
            return;
        }

        var exception = Assert.Throws<ArgumentNullException>(
            () => RevenueLine.Create(
                line.Id,
                missing == "calculation"
                    ? null! : line.Calculation,
                missing == "binding"
                    ? null!
                    : missing == "service"
                        ? line.Binding with { Service = null! }
                        : line.Binding,
                missing == "authorization"
                    ? null! : line.Authorization,
                missing == "stamp"
                    ? null! : line.Stamp));

        Assert.False(
            string.IsNullOrWhiteSpace(exception.ParamName));
    }

    [Theory]
    [InlineData("case")]
    [InlineData("service")]
    [InlineData("authorization")]
    [InlineData("stamp")]
    public void Revenue_creation_rejects_each_foreign_binding(
        string foreign)
    {
        var line = NewLine();

        var binding = line.Binding;
        var authorization = line.Authorization;
        var stamp = line.Stamp;

        switch (foreign)
        {
            case "case":
                binding = binding with
                {
                    CaseId = "OTHER-CASE"
                };
                break;

            case "service":
                binding = binding with
                {
                    Service = ChangedService(
                        binding.Service,
                        stamp: ForeignStamp(
                            binding.Service.Stamp))
                };
                break;

            case "authorization":
                authorization = ChangedAuthorization(
                    authorization,
                    stamp: ForeignStamp(
                        authorization.Stamp));
                break;

            case "stamp":
                stamp = ForeignStamp(stamp);
                break;
        }

        var error = Assert.Throws<ArgumentException>(() =>
            RevenueLine.Create(
                line.Id, line.Calculation, binding,
                authorization, stamp));

        Assert.Equal(
            "Cross-case or cross-agency revenue binding.",
            error.Message);
    }

    [Fact]
    public void Revenue_creation_requires_non_backdated_stamp()
    {
        var line = NewLine();

        var earlier = new RecordStamp(
            line.Scope.AgencyId,
            line.Calculation.KnownAsOf.AddSeconds(-1),
            line.Stamp.CreatedBy);

        var error = Assert.Throws<ArgumentException>(() =>
            RevenueLine.Create(
                line.Id, line.Calculation, line.Binding,
                line.Authorization, earlier));

        Assert.Equal(
            "Revenue line precedes its calculation snapshot.",
            error.Message);

        var later = new RecordStamp(
            line.Scope.AgencyId,
            line.Calculation.KnownAsOf.AddSeconds(1),
            line.Stamp.CreatedBy);

        var created = RevenueLine.Create(
            line.Id, line.Calculation, line.Binding,
            line.Authorization, later);

        Assert.Equal(later.CreatedAt, created.LastKnownAt);
    }

    private static BillingDayCalculation ChangeBinding(
        BillingDayCalculation c,
        string field) =>
        field switch
        {
            "agency" => c with
            {
                AgencyId = "OTHER-AGENCY"
            },
            "case" => c with
            {
                CaseId = "OTHER-CASE"
            },
            "child" => c with
            {
                ChildId = "OTHER-CHILD"
            },
            "day" => c with
            {
                LocalDay = c.LocalDay.AddDays(1)
            },
            "activity" => c with
            {
                Activity = "speech"
            },
            "policy" => c with
            {
                PolicySnapshot =
                    ChangedVersion(c.PolicySnapshot)
            },
            "rate" => c with
            {
                RateSnapshot =
                    ChangedVersion(c.RateSnapshot)
            },
            _ => throw new ArgumentException(
                "Unknown test binding.")
        };

    [Theory]
    [InlineData("agency")]
    [InlineData("case")]
    [InlineData("child")]
    [InlineData("day")]
    [InlineData("activity")]
    [InlineData("policy")]
    [InlineData("rate")]
    public void Refresh_cannot_rebind_calculation(
        string field)
    {
        var line = NewLine();

        var changed = ChangeBinding(
            line.Calculation, field);

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.RefreshCalculation(
                    changed, line.LastKnownAt));

        Assert.Equal(
            "Refreshed calculation binding mismatch.",
            error.Message);

        Assert.Equal(1, line.Revision);
    }

    [Theory]
    [InlineData("calculated")]
    [InlineData("held")]
    [InlineData("validated")]
    [InlineData("released")]
    public void Refresh_preserves_identity_and_advances_revision(
        string state)
    {
        var line = NewLine();

        line = state switch
        {
            "held" => line.Hold(
                "review", line.LastKnownAt),

            "validated" =>
                line.Validate(Review(line)),

            "released" => Released(),

            _ => line
        };

        var at = line.LastKnownAt.AddMinutes(1);

        var snapshot = line.Calculation with
        {
            KnownAsOf = at
        };

        var refreshed =
            line.RefreshCalculation(snapshot, at);

        Assert.Equal(
            RevenueState.Calculated, refreshed.State);

        Assert.Equal(line.Id, refreshed.Id);
        Assert.Equal(line.Revision + 1, refreshed.Revision);
        Assert.Equal(at, refreshed.LastKnownAt);

        Assert.Same(snapshot, refreshed.Calculation);
        Assert.Same(line.Authorization, refreshed.Authorization);
        Assert.Empty(refreshed.HoldReasons);
        Assert.Null(refreshed.Submission);
        Assert.Empty(refreshed.Payments);
    }

    [Fact]
    public void Refresh_rejects_invalid_state_and_time()
    {
        var line = Released();

        Assert.Throws<ArgumentNullException>(() =>
            line.RefreshCalculation(
                null!, line.LastKnownAt));

        var earlier = line.LastKnownAt.AddSeconds(-1);
        var later = line.LastKnownAt.AddSeconds(1);

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.RefreshCalculation(
                    line.Calculation, earlier));

        Assert.Equal(
            "Revenue operation precedes known state.",
            error.Message);

        foreach (var time in new[] { earlier, later })
        {
            var error2 =
                Assert.Throws<InvalidOperationException>(() =>
                    line.RefreshCalculation(
                        line.Calculation with
                        {
                            KnownAsOf = time
                        },
                        line.LastKnownAt));

            Assert.Equal(
                "Refreshed calculation binding mismatch.",
                error2.Message);
        }

        // Equality at both time boundaries is permitted.
        var current = line.Calculation with
        {
            KnownAsOf = line.LastKnownAt
        };

        var refreshed = line.RefreshCalculation(
            current, line.LastKnownAt);

        Assert.Equal(line.Revision + 1, refreshed.Revision);

        // The calculation may precede the recording time,
        // but must not precede the previously known state.
        var laterRefresh =
            line.RefreshCalculation(current, later);

        Assert.Equal(later, laterRefresh.LastKnownAt);

        var submitted = Submitted();

        var submittedError =
            Assert.Throws<InvalidOperationException>(() =>
                submitted.RefreshCalculation(
                    submitted.Calculation with
                    {
                        KnownAsOf = submitted.LastKnownAt
                    },
                    submitted.LastKnownAt));

        Assert.Equal(
            "Operation not permitted from Submitted.",
            submittedError.Message);
    }

    [Theory]
    [InlineData("discipline")]
    [InlineData("service_authorization")]
    [InlineData("authorization_service")]
    [InlineData("binding_version")]
    [InlineData("current_id")]
    [InlineData("current_service")]
    [InlineData("current_agency")]
    [InlineData("current_period")]
    [InlineData("current_future")]
    public void Each_authorization_binding_is_independently_required(
        string field)
    {
        var line = NewLine();
        var binding = line.Binding;
        var authorization = line.Authorization;

        switch (field)
        {
            case "discipline":
                binding = binding with
                {
                    Service = ChangedService(
                        binding.Service,
                        discipline: "speech")
                };
                break;

            case "service_authorization":
                binding = binding with
                {
                    Service = ChangedService(
                        binding.Service,
                        authorization: "WRONG-AUTH")
                };
                break;

            case "authorization_service":
                authorization = ChangedAuthorization(
                    authorization,
                    service: "WRONG-SERVICE");
                break;

            case "binding_version":
                binding = binding with
                {
                    AuthorizationVersion = 2
                };
                break;
        }

        line = RevenueLine.Create(
            line.Id, line.Calculation,
            binding, authorization, line.Stamp);

        var current = field switch
        {
            "current_id" => ChangedAuthorization(
                authorization, id: "OTHER-AUTH"),

            "current_service" => ChangedAuthorization(
                authorization, service: "OTHER-SERVICE"),

            "current_agency" => ChangedAuthorization(
                authorization,
                stamp: ForeignStamp(authorization.Stamp)),

            "current_period" => ChangedAuthorization(
                authorization,
                period: new DateWindow(
                    authorization.Period.Start.AddDays(1),
                    authorization.Period.End)),

            "current_future" => ChangedAuthorization(
                authorization,
                stamp: new RecordStamp(
                    line.Scope.AgencyId,
                    ReviewTime.AddSeconds(1),
                    line.Stamp.CreatedBy)),

            _ => authorization
        };

        var held = line.Validate(
            Review(line) with
            {
                Authorization = current
            });

        Assert.Equal(RevenueState.Held, held.State);

        Assert.Contains(
            "authorization_mismatch", held.HoldReasons);

        Assert.Null(held.Submission);
    }

    [Fact]
    public void Authorization_known_at_review_boundary_is_valid()
    {
        var line = NewLine();

        var current = ChangedAuthorization(
            line.Authorization,
            stamp: new RecordStamp(
                line.Scope.AgencyId,
                ReviewTime,
                line.Stamp.CreatedBy));

        var result = line.Validate(
            Review(line) with
            {
                Authorization = current
            });

        Assert.Equal(RevenueState.Validated, result.State);
        Assert.Empty(result.HoldReasons);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(41)]
    public void Available_balance_must_be_within_authorization(
        int available)
    {
        var line = NewLine();

        var result = line.Validate(
            Review(line) with
            {
                AvailableUnits = available
            });

        Assert.Equal(RevenueState.Held, result.State);

        Assert.Contains(
            "authorization_balance_insufficient",
            result.HoldReasons);
    }

    [Fact]
    public void Validation_and_hold_require_valid_inputs()
    {
        var line = NewLine();

        Assert.Throws<ArgumentNullException>(() =>
            line.Validate(null!));

        Assert.Throws<ArgumentNullException>(() =>
            line.Validate(
                Review(line) with
                {
                    Authorization = null!
                }));

        Assert.Throws<ArgumentException>(() =>
            line.Hold(" ", line.LastKnownAt));

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.Validate(
                    Review(line,
                        line.LastKnownAt.AddSeconds(-1))));

        Assert.Equal(
            "Revenue operation precedes known state.",
            error.Message);

        var scopeError =
            Assert.Throws<ArgumentException>(() =>
                line.Validate(
                    Review(line) with
                    {
                        Scope = line.Scope with
                        {
                            LineId = "OTHER-LINE"
                        }
                    }));

        Assert.Equal(
            "Revenue operation scope mismatch.",
            scopeError.Message);
    }

    [Theory]
    [InlineData("held")]
    [InlineData("negative_units")]
    [InlineData("missing_amount")]
    [InlineData("negative_amount")]
    [InlineData("fractional_cent")]
    [InlineData("oversized_amount")]
    [InlineData("negative_minutes")]
    [InlineData("counted_exceeds_computed")]
    [InlineData("fractional_computed")]
    [InlineData("fractional_counted")]
    [InlineData("oversized_minutes")]
    [InlineData("zero_units_with_amount")]
    public void Invalid_calculation_cannot_be_released(
        string failure)
    {
        var c = NewLine().Calculation;

        c = failure switch
        {
            "held" => c with
            {
                Holds = new[]
                {
                    new IntervalHold(
                        "$day", "synthetic_hold")
                }
            },
            "negative_units" => c with { Units = -1 },
            "missing_amount" => c with { Amount = null },
            "negative_amount" => c with { Amount = -1m },
            "fractional_cent" => c with { Amount = 1.001m },
            "oversized_amount" => c with
            {
                Amount = 10000000000000000m
            },
            "negative_minutes" => c with
            {
                CountedMinutes = -1m
            },
            "counted_exceeds_computed" => c with
            {
                CountedMinutes = c.ComputedMinutes + 1
            },
            "fractional_computed" => c with
            {
                ComputedMinutes = c.ComputedMinutes + 0.5m
            },
            "fractional_counted" => c with
            {
                CountedMinutes = c.CountedMinutes - 0.5m
            },
            "oversized_minutes" => c with
            {
                ComputedMinutes = (decimal)int.MaxValue + 1
            },
            "zero_units_with_amount" => c with
            {
                Units = 0
            },
            _ => throw new ArgumentException()
        };

        var line = NewLine(c);

        var held = line.Validate(Review(line));

        Assert.Equal(RevenueState.Held, held.State);

        Assert.Contains(
            "calculation_held_or_invalid", held.HoldReasons);

        var released = held.Release(
            Review(held, held.LastKnownAt));

        Assert.Equal(RevenueState.Held, released.State);
        Assert.Null(released.Submission);
        Assert.Empty(released.Payments);
    }

    [Fact]
    public void Empty_day_is_valid_but_cannot_consume_units()
    {
        var c = NewLine().Calculation with
        {
            ComputedMinutes = 0m,
            CountedMinutes = 0m,
            Units = 0,
            Amount = 0m,
            Trace = Array.Empty<BillingEventTrace>()
        };

        var line = NewLine(c);

        var held = line.Validate(
            Review(line) with
            {
                AvailableUnits = 0
            });

        Assert.Equal(RevenueState.Held, held.State);

        Assert.Equal(
            "no_billable_units",
            Assert.Single(held.HoldReasons));
    }

    [Theory]
    [InlineData("zero_amount")]
    [InlineData("maximum_amount")]
    [InlineData("maximum_minutes")]
    [InlineData("zero_counted_minutes")]
    public void Calculation_representation_boundaries_are_not_truncated(
        string boundary)
    {
        // These synthetic representation checks do not create
        // authoritative production billing policies.
        var c = NewLine().Calculation;

        c = boundary switch
        {
            "zero_amount" => c with { Amount = 0m },
            "maximum_amount" => c with
            {
                Amount = 9999999999999999.99m
            },
            "maximum_minutes" => c with
            {
                ComputedMinutes = int.MaxValue
            },
            "zero_counted_minutes" => c with
            {
                CountedMinutes = 0m
            },
            _ => throw new ArgumentException()
        };

        var line = NewLine(c);

        var validated = line.Validate(Review(line));

        Assert.DoesNotContain(
            "calculation_held_or_invalid",
            validated.HoldReasons);

        Assert.Equal(c.Amount, validated.Calculation.Amount);
        Assert.Equal(
            c.ComputedMinutes,
            validated.Calculation.ComputedMinutes);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("key")]
    public void Submission_requires_nonblank_identity(
        string missing)
    {
        var line = Released();
        var request = SubmissionFor(line);

        request = missing == "id"
            ? request with { SubmissionId = " " }
            : request with { IdempotencyKey = " " };

        Assert.Throws<ArgumentException>(() =>
            line.Submit(
                request,
                Review(line, line.LastKnownAt)));
    }

    [Fact]
    public void Submission_request_and_scope_are_required()
    {
        var line = Released();

        Assert.Throws<ArgumentNullException>(() =>
            line.Submit(
                null!, Review(line, line.LastKnownAt)));

        Assert.Throws<ArgumentException>(() =>
            line.Submit(
                SubmissionFor(line) with
                {
                    Scope = line.Scope with
                    {
                        CaseId = "OTHER-CASE"
                    }
                },
                Review(line, line.LastKnownAt)));

        var submitted = Submitted();

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                submitted.Submit(
                    submitted.Submission!.Request with
                    {
                        SubmissionId = "CONFLICTING-SUBMISSION"
                    },
                    Review(submitted, submitted.LastKnownAt)));

        Assert.Equal(
            "Conflicting submission retransmission.",
            error.Message);
    }

    [Theory]
    [InlineData("backdated_known")]
    [InlineData("backdated_effective")]
    [InlineData("future_effective")]
    [InlineData("later_review")]
    public void Submission_chronology_is_independently_enforced(
        string failure)
    {
        var line = Released();

        var request = SubmissionFor(line);
        var review = Review(line, line.LastKnownAt);

        string expected;

        switch (failure)
        {
            case "backdated_known":
                request = request with
                {
                    KnownAt = line.LastKnownAt.AddSeconds(-1)
                };
                expected = "Revenue operation precedes known state.";
                break;

            case "backdated_effective":
                request = request with
                {
                    EffectiveAt = line.LastKnownAt.AddSeconds(-1)
                };
                expected = "Invalid submission chronology.";
                break;

            case "future_effective":
                request = request with
                {
                    EffectiveAt = request.KnownAt.AddSeconds(1)
                };
                expected = "Invalid submission chronology.";
                break;

            default:
                review = review with
                {
                    KnownAt = request.EffectiveAt.AddSeconds(1)
                };
                expected = "Submission precedes its eligibility review.";
                break;
        }

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.Submit(request, review));

        Assert.Equal(expected, error.Message);
        Assert.Null(line.Submission);
    }

    [Fact]
    public void Submission_allows_exact_chronology_and_key_limit()
    {
        var line = Released();

        var request = SubmissionFor(line) with
        {
            EffectiveAt = line.LastKnownAt,
            KnownAt = line.LastKnownAt,
            IdempotencyKey = new string('K', 200)
        };

        var review = Review(
            line, line.LastKnownAt);

        var submitted = line.Submit(request, review);

        Assert.Equal(
            RevenueState.Submitted, submitted.State);

        Assert.Equal(
            request.IdempotencyKey,
            submitted.Submission!.Request.IdempotencyKey);

        var error = Assert.Throws<ArgumentException>(() =>
            line.Submit(
                request with
                {
                    IdempotencyKey = new string('K', 201)
                },
                review));

        Assert.Equal(
            "Idempotency key is too long.",
            error.Message);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("key")]
    [InlineData("long_key")]
    [InlineData("scope")]
    public void Payment_requires_valid_identity_and_scope(
        string failure)
    {
        var line = Submitted();

        var request = PaymentFor(line);

        request = failure switch
        {
            "id" => request with { RemittanceId = " " },
            "key" => request with { IdempotencyKey = " " },
            "long_key" => request with
            {
                IdempotencyKey = new string('K', 201)
            },
            _ => request with
            {
                Scope = line.Scope with
                {
                    LineId = "WRONG-LINE"
                }
            }
        };

        Assert.Throws<ArgumentException>(() =>
            line.PostPayment(request));

        Assert.Empty(line.Payments);
    }

    [Fact]
    public void Payment_requires_request_and_submitted_state()
    {
        var submitted = Submitted();

        Assert.Throws<ArgumentNullException>(() =>
            submitted.PostPayment(null!));

        var line = NewLine();

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.PostPayment(
                    PaymentFor(submitted) with
                    {
                        Scope = line.Scope
                    }));

        Assert.Equal(
            "Operation not permitted from Calculated.",
            error.Message);
    }

    [Theory]
    [InlineData("before_submission")]
    [InlineData("future")]
    public void Invalid_payment_effective_time_requires_review(
        string failure)
    {
        var line = Submitted();
        var request = PaymentFor(line);

        var time = failure == "before_submission"
            ? line.Submission!.Request.EffectiveAt
                .AddSeconds(-1)
            : request.KnownAt.AddSeconds(1);

        var result = line.PostPayment(
            request with { EffectiveAt = time });

        Assert.Equal(
            PaymentOutcome.ReviewRequired, result.Outcome);

        Assert.Equal(
            "payment_chronology_invalid", result.Reason);

        Assert.Same(line, result.Line);
        Assert.Empty(result.Line.Payments);
    }

    [Fact]
    public void Payment_known_time_cannot_be_backdated()
    {
        var line = Submitted();

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.PostPayment(
                    PaymentFor(line) with
                    {
                        KnownAt = line.LastKnownAt.AddSeconds(-1)
                    }));

        Assert.Equal(
            "Revenue operation precedes known state.",
            error.Message);
    }

    [Fact]
    public void Payment_may_be_effective_at_submission_time()
    {
        var line = Submitted();

        var request = PaymentFor(line) with
        {
            EffectiveAt =
                line.Submission!.Request.EffectiveAt
        };

        var result = line.PostPayment(request);

        Assert.Equal(PaymentOutcome.Applied, result.Outcome);
        Assert.Equal(
            request, Assert.Single(result.Line.Payments));
    }

    [Fact]
    public void Zero_remittance_is_retained_without_payment_effect()
    {
        var line = Submitted();

        var payment = line.PostPayment(
            PaymentFor(line, 0m));

        Assert.Equal(PaymentOutcome.Applied, payment.Outcome);
        Assert.Equal(0m, payment.Line.PaidAmount);
        Assert.Single(payment.Line.Payments);

        var reconciled = payment.Line.Reconcile(
            payment.Line.LastKnownAt);

        Assert.Equal(
            RevenueState.ReconciliationReview,
            reconciled.State);

        Assert.Equal(
            "remittance_difference",
            Assert.Single(reconciled.HoldReasons));
    }

    [Fact]
    public void Cumulative_payments_cannot_exceed_money_representation()
    {
        const decimal maximum = 9999999999999999.99m;

        var line = Submitted();

        var firstRequest = PaymentFor(
            line, maximum - 1m);

        var first = line.PostPayment(firstRequest);

        Assert.Equal(PaymentOutcome.Applied, first.Outcome);

        var secondRequest = firstRequest with
        {
            RemittanceId = "SECOND",
            IdempotencyKey = "SECOND-KEY",
            Amount = 1m,
            KnownAt = first.Line.LastKnownAt.AddMinutes(1)
        };

        var second = first.Line.PostPayment(secondRequest);

        Assert.Equal(PaymentOutcome.Applied, second.Outcome);
        Assert.Equal(maximum, second.Line.PaidAmount);

        Assert.Equal(
            new[] { firstRequest, secondRequest },
            second.Line.Payments.ToArray());

        var overflow = second.Line.PostPayment(
            secondRequest with
            {
                RemittanceId = "OVERFLOW",
                IdempotencyKey = "OVERFLOW-KEY",
                Amount = 0.01m
            });

        Assert.Equal(
            PaymentOutcome.ReviewRequired, overflow.Outcome);

        Assert.Equal(
            "payment_amount_invalid", overflow.Reason);

        Assert.Equal(maximum, overflow.Line.PaidAmount);
        Assert.Equal(2, overflow.Line.Payments.Count);
    }

    // Signed corrections must independently preserve every
    // identity, chronology and source-lineage constraint.

    [Theory]
    [InlineData("agency")]
    [InlineData("case")]
    [InlineData("child")]
    [InlineData("day")]
    [InlineData("activity")]
    [InlineData("policy")]
    [InlineData("rate")]
    public void Correction_cannot_rebind_financial_snapshot(
        string field)
    {
        var line = Paid();

        var evidence = CorrectionFor(
            line, out var kind);

        var calculation =
            M3BillingScenarios.CorrectedCalculation(
                evidence, kind);

        var stamp = new RecordStamp(
            line.Scope.AgencyId,
            evidence.KnownAt,
            line.Stamp.CreatedBy);

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.CreateCorrection(
                    "CORRECTION",
                    ChangeBinding(calculation, field),
                    evidence, stamp));

        Assert.Equal(
            "Correction calculation binding mismatch.",
            error.Message);

        Assert.Equal(38.18m, line.PaidAmount);
    }

    [Theory]
    [InlineData("held")]
    [InlineData("invalid_amount")]
    public void Correction_requires_usable_calculation(
        string failure)
    {
        var line = Paid();

        var evidence = CorrectionFor(
            line, out var kind);

        var c = M3BillingScenarios.CorrectedCalculation(
            evidence, kind);

        c = failure == "held"
            ? c with
            {
                Holds = new[]
                {
                    new IntervalHold(
                        "$day", "synthetic_hold")
                }
            }
            : c with { Amount = -1m };

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.CreateCorrection(
                    "CORRECTION", c, evidence,
                    new RecordStamp(
                        line.Scope.AgencyId,
                        evidence.KnownAt,
                        line.Stamp.CreatedBy)));

        Assert.Equal(
            "Correction calculation is held or invalid.",
            error.Message);
    }

    [Theory]
    [InlineData("missing_original")]
    [InlineData("missing_corrected")]
    [InlineData("wrong_predecessor")]
    [InlineData("wrong_blob")]
    [InlineData("event_too_early")]
    [InlineData("event_too_late")]
    [InlineData("original_retained")]
    public void Correction_requires_exact_persisted_event_lineage(
        string failure)
    {
        var line = Paid();

        var evidence = CorrectionFor(
            line, out var kind);

        var c = M3BillingScenarios.CorrectedCalculation(
            evidence, kind);

        var snapshot = c.SourceSnapshot;

        var original =
            line.Calculation.SourceSnapshot.Events.Single(
                e => e.Id == evidence.PreviousEventId);

        var corrected = snapshot.Events.Single(
            e => e.Id == evidence.CorrectedEventId);

        if (failure == "missing_original")
        {
            evidence = evidence with
            {
                PreviousEventId = "MISSING-ORIGINAL"
            };
        }
        else if (failure == "missing_corrected")
        {
            evidence = evidence with
            {
                CorrectedEventId = "MISSING-CORRECTED"
            };
        }
        else if (failure == "original_retained")
        {
            c = c with
            {
                SourceSnapshot = snapshot.WithEvent(original)
            };
        }
        else
        {
            var modified = new CaseEvent(
                corrected.Id,
                corrected.CaseId,
                corrected.Kind,
                corrected.AuthorId,
                corrected.ParticipantId,
                corrected.Channel,
                corrected.Start,
                corrected.End,
                corrected.ConfirmedFacts,
                failure == "wrong_blob"
                    ? "WRONG-BLOB" : corrected.SourceBlobId,
                corrected.BusinessEffectiveAt,
                failure == "event_too_early"
                    ? evidence.KnownAt.AddSeconds(-1)
                    : failure == "event_too_late"
                        ? c.KnownAsOf.AddSeconds(1)
                        : corrected.SystemKnownAt,
                failure == "wrong_predecessor"
                    ? "WRONG-EVENT"
                    : corrected.PreviousEventId,
                corrected.Stamp);

            c = c with
            {
                SourceSnapshot = new CaseSnapshot(
                    snapshot.Case,
                    snapshot.Events.Select(e =>
                        e.Id == corrected.Id
                            ? modified : e))
            };
        }

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.CreateCorrection(
                    "CORRECTION", c, evidence,
                    new RecordStamp(
                        line.Scope.AgencyId,
                        evidence.KnownAt,
                        line.Stamp.CreatedBy)));

        Assert.Equal(
            "Signed correction lineage is not established.",
            error.Message);

        Assert.Equal(38.18m, line.PaidAmount);
        Assert.Single(line.Payments);
    }

    [Theory]
    [InlineData("equal_signature_and_known")]
    [InlineData("signature_at_original_cutoff")]
    [InlineData("later_calculation")]
    [InlineData("later_stamp")]
    public void Valid_correction_time_boundaries_preserve_history(
        string boundary)
    {
        var line = Paid();

        var evidence = CorrectionFor(
            line, out var kind);

        evidence = boundary switch
        {
            "equal_signature_and_known" =>
                evidence with
                {
                    SignedAt = evidence.KnownAt
                },

            "signature_at_original_cutoff" =>
                evidence with
                {
                    SignedAt = line.Calculation.KnownAsOf
                },

            _ => evidence
        };

        var c = M3BillingScenarios.CorrectedCalculation(
            evidence, kind);

        if (boundary == "later_calculation")
            c = c with
            {
                KnownAsOf = c.KnownAsOf.AddSeconds(1)
            };

        var stamp = new RecordStamp(
            line.Scope.AgencyId,
            boundary == "later_stamp"
                ? c.KnownAsOf.AddSeconds(1)
                : c.KnownAsOf,
            line.Stamp.CreatedBy);

        var correction = line.CreateCorrection(
            "CORRECTION", c, evidence, stamp);

        Assert.Equal(
            RevenueState.CorrectionReview, correction.State);

        Assert.Equal(
            "correction_review",
            Assert.Single(correction.HoldReasons));

        Assert.Equal<decimal?>(
            19.09m, correction.Correction!.PaidDifference);

        Assert.Equal(38.18m, line.PaidAmount);
        Assert.Empty(correction.Payments);
    }

    [Fact]
    public void Correction_cannot_reuse_original_calculation_cutoff()
    {
        var line = Paid();

        var evidence = CorrectionFor(
            line, out var kind);

        var c = M3BillingScenarios.CorrectedCalculation(
            evidence, kind);

        evidence = evidence with
        {
            SignedAt = line.Calculation.KnownAsOf,
            KnownAt = line.Calculation.KnownAsOf
        };

        c = c with
        {
            KnownAsOf = line.Calculation.KnownAsOf
        };

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.CreateCorrection(
                    "CORRECTION", c, evidence,
                    new RecordStamp(
                        line.Scope.AgencyId,
                        line.LastKnownAt,
                        line.Stamp.CreatedBy)));

        Assert.Equal(
            "Correction evidence is invalid.",
            error.Message);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("calculation")]
    [InlineData("evidence")]
    [InlineData("stamp")]
    [InlineData("scope")]
    [InlineData("chronology")]
    public void Correction_requires_complete_authorized_inputs(
        string failure)
    {
        var line = Paid();

        var evidence = CorrectionFor(
            line, out var kind);

        var c = M3BillingScenarios.CorrectedCalculation(
            evidence, kind);

        var stamp = new RecordStamp(
            line.Scope.AgencyId,
            evidence.KnownAt,
            line.Stamp.CreatedBy);

        if (failure == "id")
        {
            Assert.Throws<ArgumentException>(() =>
                line.CreateCorrection(
                    " ", c, evidence, stamp));
        }
        else if (failure == "scope")
        {
            Assert.Throws<ArgumentException>(() =>
                line.CreateCorrection(
                    "CORRECTION", c,
                    evidence with
                    {
                        Scope = line.Scope with
                        {
                            LineId = "WRONG-LINE"
                        }
                    },
                    stamp));
        }
        else if (failure == "chronology")
        {
            var error =
                Assert.Throws<InvalidOperationException>(() =>
                    line.CreateCorrection(
                        "CORRECTION", c, evidence,
                        new RecordStamp(
                            line.Scope.AgencyId,
                            line.LastKnownAt.AddSeconds(-1),
                            line.Stamp.CreatedBy)));

            Assert.Equal(
                "Revenue operation precedes known state.",
                error.Message);
        }
        else
        {
            Assert.Throws<ArgumentNullException>(() =>
                line.CreateCorrection(
                    "CORRECTION",
                    failure == "calculation" ? null! : c,
                    failure == "evidence" ? null! : evidence,
                    failure == "stamp" ? null! : stamp));
        }

        Assert.Equal(38.18m, line.PaidAmount);
    }

    [Fact]
    public void Correction_is_forbidden_before_submission()
    {
        var line = NewLine();

        var evidence = CorrectionFor(
            line, out var kind);

        var c = M3BillingScenarios.CorrectedCalculation(
            evidence, kind);

        var error =
            Assert.Throws<InvalidOperationException>(() =>
                line.CreateCorrection(
                    "CORRECTION", c, evidence,
                    new RecordStamp(
                        line.Scope.AgencyId,
                        evidence.KnownAt,
                        line.Stamp.CreatedBy)));

        Assert.Equal(
            "Operation not permitted from Calculated.",
            error.Message);
    }
}
