using System.Globalization;
using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M3RevenueScenarios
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
}
