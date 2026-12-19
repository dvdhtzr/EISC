using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5RevenueOperationsMutationCoverageTests
{
    private static DateTimeOffset At(int hour) =>
        new(2026, 12, 19, hour, 0, 0, TimeSpan.Zero);

    private static RevenueRateEvidence Rate(
        string currency = "USD",
        decimal amount = 38.18m,
        bool verified = true,
        string evidenceId = "RATE-EVIDENCE",
        DateOnly? from = null,
        DateOnly? to = null) =>
        new(
            "RATE-1",
            1,
            from ?? new DateOnly(2026, 1, 1),
            to,
            currency,
            amount,
            verified,
            evidenceId);

    private static RevenueEligibilityEvidence Evidence(
        bool eligibility = true,
        bool signature = true,
        bool credentials = true,
        bool order = true,
        bool authorization = true,
        bool serviceDate = true,
        bool duplicateClear = true,
        bool intervalClear = true,
        bool timely = true,
        bool exceptionReview = false,
        string evidenceId = "CLAIM-EVIDENCE") =>
        new(
            eligibility,
            signature,
            credentials,
            order,
            authorization,
            serviceDate,
            duplicateClear,
            intervalClear,
            timely,
            exceptionReview,
            evidenceId);

    private static RevenueClaimInput Input(
        RevenueActivity activity = RevenueActivity.Coordination,
        RevenueUnitBasis basis = RevenueUnitBasis.CoordinationMinutes,
        int units = 2,
        RevenueRateEvidence? rate = null,
        IEnumerable<RevenueRateModifier>? modifiers = null,
        RevenueEligibilityEvidence? evidence = null,
        DateTimeOffset? knownAt = null) =>
        new(
            "AGY-A",
            "CASE-1",
            "SERVICE-1",
            "CLAIM-1",
            activity,
            basis,
            new DateOnly(2026, 12, 19),
            units,
            rate ?? Rate(),
            modifiers ?? (IEnumerable<RevenueRateModifier>)new[] { new RevenueRateModifier("STANDARD", 1m, true) },
            evidence ?? Evidence(),
            knownAt ?? At(12));

    private static RevenueClaim AcceptedClaim() =>
        RevenueClaim.Receive(Input()).Claim.Review().Claim;

    private static RevenueTransfer SentTransfer() =>
        RevenueTransfer.Prepare(
                "AGY-A",
                "CASE-1",
                "CLAIM-1",
                "v1",
                "MANUAL-DEST",
                "ATTEMPT-1",
                At(1))
            .Sent(At(2));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Blank_claim_identity_is_rejected(int slot)
    {
        var values = new[] { "AGY-A", "CASE-1", "SERVICE-1", "CLAIM-1" };
        values[slot] = " ";

        Assert.Throws<ArgumentException>(() =>
            new RevenueClaimInput(
                values[0],
                values[1],
                values[2],
                values[3],
                RevenueActivity.Coordination,
                RevenueUnitBasis.CoordinationMinutes,
                new DateOnly(2026, 12, 19),
                1,
                Rate(),
                (IEnumerable<RevenueRateModifier>)new[] { new RevenueRateModifier("STANDARD", 1m, true) },
                Evidence(),
                At(12)));
    }

    [Fact]
    public void Null_rate_evidence_and_modifiers_are_rejected()
    {
        var modifiers =
            (IEnumerable<RevenueRateModifier>)new[] {
                new RevenueRateModifier("STANDARD", 1m, true)
            };

        Assert.Throws<ArgumentNullException>(() =>
            new RevenueClaimInput(
                "AGY-A", "CASE-1", "SERVICE-1", "CLAIM-1",
                RevenueActivity.Coordination,
                RevenueUnitBasis.CoordinationMinutes,
                new DateOnly(2026, 12, 19),
                1,
                null!,
                modifiers,
                Evidence(),
                At(12)));

        Assert.Throws<ArgumentNullException>(() =>
            new RevenueClaimInput(
                "AGY-A", "CASE-1", "SERVICE-1", "CLAIM-1",
                RevenueActivity.Coordination,
                RevenueUnitBasis.CoordinationMinutes,
                new DateOnly(2026, 12, 19),
                1,
                Rate(),
                (IEnumerable<RevenueRateModifier>)null!,
                Evidence(),
                At(12)));

        Assert.Throws<ArgumentNullException>(() =>
            new RevenueClaimInput(
                "AGY-A", "CASE-1", "SERVICE-1", "CLAIM-1",
                RevenueActivity.Coordination,
                RevenueUnitBasis.CoordinationMinutes,
                new DateOnly(2026, 12, 19),
                1,
                Rate(),
                modifiers,
                null!,
                At(12)));
    }
    [Fact]
    public void Blank_and_duplicate_modifier_codes_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            Input(modifiers: new[] {
                new RevenueRateModifier(" ", 1m, true)
            }));

        Assert.Throws<ArgumentException>(() =>
            Input(modifiers: new[] {
                new RevenueRateModifier("STANDARD", 1m, true),
                new RevenueRateModifier("STANDARD", 1m, true)
            }));
    }

    [Theory]
    [InlineData(false, true, true, true, true, true, true, true, true)]
    [InlineData(true, false, true, true, true, true, true, true, true)]
    [InlineData(true, true, false, true, true, true, true, true, true)]
    [InlineData(true, true, true, false, true, true, true, true, true)]
    [InlineData(true, true, true, true, false, true, true, true, true)]
    [InlineData(true, true, true, true, true, false, true, true, true)]
    [InlineData(true, true, true, true, true, true, false, true, true)]
    [InlineData(true, true, true, true, true, true, true, false, true)]
    public void Each_missing_evidence_dimension_requires_review(
        bool eligibility,
        bool signature,
        bool credentials,
        bool order,
        bool authorization,
        bool serviceDate,
        bool duplicateClear,
        bool intervalClear,
        bool timely)
    {
        var result = RevenueClaim.Receive(Input(
            evidence: Evidence(
                eligibility,
                signature,
                credentials,
                order,
                authorization,
                serviceDate,
                duplicateClear,
                intervalClear,
                timely)));

        Assert.Equal(RevenueClaimStatus.IssueReview, result.Claim.Status);
        Assert.NotEmpty(result.Reasons);
        Assert.Equal(result.Reasons.Distinct().Count(), result.Reasons.Count);
    }

    [Fact]
    public void Untimely_filing_is_allowed_only_with_exception_review()
    {
        var withoutReview = RevenueClaim.Receive(Input(
            evidence: Evidence(timely: false)));

        Assert.Contains(
            "timely_filing_exception_review_required",
            withoutReview.Reasons);

        var withReview = RevenueClaim.Receive(Input(
            evidence: Evidence(timely: false, exceptionReview: true)));

        Assert.DoesNotContain(
            "timely_filing_exception_review_required",
            withReview.Reasons);
    }

    [Theory]
    [InlineData(RevenueActivity.Coordination, RevenueUnitBasis.EvaluationUnit)]
    [InlineData(RevenueActivity.Evaluation, RevenueUnitBasis.CoordinationMinutes)]
    [InlineData(RevenueActivity.DirectService, RevenueUnitBasis.CoordinationMinutes)]
    public void Activity_and_unit_basis_must_match(
        RevenueActivity activity,
        RevenueUnitBasis basis)
    {
        var result = RevenueClaim.Receive(Input(activity, basis));

        Assert.Equal(RevenueClaimStatus.IssueReview, result.Claim.Status);
        Assert.NotEmpty(result.Reasons);
    }

    [Fact]
    public void Effective_rate_boundaries_are_inclusive()
    {
        var serviceDate = new DateOnly(2026, 12, 19);

        var fromBoundary = RevenueClaim.Receive(Input(
            rate: Rate(from: serviceDate)));

        var toBoundary = RevenueClaim.Receive(Input(
            rate: Rate(from: new DateOnly(2026, 1, 1), to: serviceDate)));

        Assert.DoesNotContain(
            "rate_not_effective_on_service_date",
            fromBoundary.Reasons);

        Assert.DoesNotContain(
            "rate_not_effective_on_service_date",
            toBoundary.Reasons);
    }

    [Fact]
    public void Invalid_rate_evidence_is_rejected()
    {
        Assert.Contains(
            "rate_evidence_missing",
            RevenueClaim.Receive(Input(rate: Rate(verified: false))).Reasons);

        Assert.Contains(
            "rate_evidence_missing",
            RevenueClaim.Receive(Input(rate: Rate(evidenceId: " "))).Reasons);

        Assert.Contains(
            "unsupported_or_invalid_rate",
            RevenueClaim.Receive(Input(rate: Rate(currency: "EUR"))).Reasons);

        Assert.Throws<InvalidOperationException>(() =>
            RevenueClaim.Receive(Input(rate: Rate(amount: -1m))));

        Assert.Throws<InvalidOperationException>(() =>
            RevenueClaim.Receive(Input(rate: Rate(amount: 1.001m))));
    }
    [Theory]
    [InlineData(false, 1.0)]
    [InlineData(true, 0.0)]
    [InlineData(true, 10.0001)]
    [InlineData(true, 11.0)]
    [InlineData(true, 1.00001)]
    public void Invalid_modifiers_require_review(bool verified, double multiplier)
    {
        var result = RevenueClaim.Receive(Input(
            rate: Rate(amount: 10000m),
            modifiers: new[] {
                new RevenueRateModifier(
                    "MODIFIER",
                    (decimal)multiplier,
                    verified)
            }));

        Assert.Contains(
            "unsupported_or_unverified_modifier",
            result.Reasons);
    }

    [Fact]
    public void Modifier_multiplication_is_applied_to_calculation()
    {
        var result = RevenueClaim.Receive(Input(
            units: 2,
            rate: Rate(amount: 10m),
            modifiers: new[] {
                new RevenueRateModifier("A", 1.5m, true),
                new RevenueRateModifier("B", 2m, true)
            }));

        Assert.Equal(60m, result.Claim.CalculatedAmount);
    }

    [Fact]
    public void Review_rejects_invalid_evidence_and_accepts_valid_claim()
    {
        var invalid = RevenueClaim.Receive(Input(
            evidence: Evidence(authorization: false)));

        Assert.Equal(RevenueClaimStatus.Rejected, invalid.Claim.Review().Claim.Status);

        var valid = RevenueClaim.Receive(Input());

        Assert.Equal(RevenueClaimStatus.Accepted, valid.Claim.Review().Claim.Status);
    }

    [Fact]
    public void Submit_requires_accepted_state_identity_and_chronology()
    {
        var received = RevenueClaim.Receive(Input()).Claim;

        Assert.Throws<InvalidOperationException>(() =>
            received.Submit("SUB-1", At(13)));

        var accepted = received.Review().Claim;

        Assert.Throws<ArgumentException>(() =>
            accepted.Submit(" ", At(13)));

        Assert.Throws<InvalidOperationException>(() =>
            accepted.Submit("SUB-1", At(11)));

        Assert.Equal(
            "SUB-1",
            accepted.Submit("SUB-1", At(13)).SubmissionId);
    }

    [Theory]
    [InlineData(RevenueClaimStatus.Accepted)]
    [InlineData(RevenueClaimStatus.Denied)]
    [InlineData(RevenueClaimStatus.Rejected)]
    public void Allowed_claim_responses_are_recorded(RevenueClaimStatus response)
    {
        var result = AcceptedClaim().RecordResponse(response, "external response", At(13));

        Assert.Equal(response, result.Status);
        Assert.Equal(new[] { "external response" }, result.Reasons);
    }

    [Fact]
    public void Invalid_claim_responses_and_reasons_are_rejected()
    {
        var claim = AcceptedClaim();

        Assert.Throws<ArgumentException>(() =>
            claim.RecordResponse(RevenueClaimStatus.Paid, "reason", At(13)));

        Assert.Throws<ArgumentException>(() =>
            claim.RecordResponse(RevenueClaimStatus.Denied, " ", At(13)));

        Assert.Throws<InvalidOperationException>(() =>
            RevenueClaim.Receive(Input()).Claim.RecordResponse(
                RevenueClaimStatus.Denied,
                "reason",
                At(13)));
    }

    [Fact]
    public void Remittance_requires_submission_and_valid_amount()
    {
        var accepted = AcceptedClaim();

        Assert.Throws<InvalidOperationException>(() =>
            accepted.RecordRemittance("REMIT-1", 10m, "EVIDENCE", At(13)));

        var submitted = accepted.Submit("SUB-1", At(13));

        Assert.Throws<InvalidOperationException>(() =>
            submitted.RecordRemittance("REMIT-1", -1m, "EVIDENCE", At(14)));

        Assert.Throws<InvalidOperationException>(() =>
            submitted.RecordRemittance("REMIT-1", 76.37m, "EVIDENCE", At(14)));

        Assert.Throws<ArgumentException>(() =>
            submitted.RecordRemittance(" ", 10m, "EVIDENCE", At(14)));

        Assert.Throws<ArgumentException>(() =>
            submitted.RecordRemittance("REMIT-1", 10m, " ", At(14)));

        Assert.Throws<InvalidOperationException>(() =>
            submitted.RecordRemittance("REMIT-1", 10m, "EVIDENCE", At(12)));
    }

    [Fact]
    public void Full_and_partial_remittance_have_distinct_outcomes()
    {
        var submitted = AcceptedClaim().Submit("SUB-1", At(13));

        var paid = submitted.RecordRemittance(
            "REMIT-FULL",
            submitted.CalculatedAmount,
            "EVIDENCE-FULL",
            At(14));

        var partial = submitted.RecordRemittance(
            "REMIT-PARTIAL",
            submitted.CalculatedAmount - 1m,
            "EVIDENCE-PARTIAL",
            At(14));

        Assert.Equal(RevenueClaimStatus.Paid, paid.Status);
        Assert.Empty(paid.Reasons);
        Assert.Equal(RevenueClaimStatus.Partial, partial.Status);
        Assert.Equal(new[] { "partial_remittance" }, partial.Reasons);
    }

    [Fact]
    public void Unmatched_remittance_requires_reason_and_chronology()
    {
        var submitted = AcceptedClaim().Submit("SUB-1", At(13));

        Assert.Throws<ArgumentException>(() =>
            submitted.MarkUnmatchedRemittance("REMIT-1", " ", At(14)));

        Assert.Throws<InvalidOperationException>(() =>
            submitted.MarkUnmatchedRemittance("REMIT-1", "unmatched", At(12)));

        var result = submitted.MarkUnmatchedRemittance(
            "REMIT-1",
            "unmatched",
            At(14));

        Assert.Equal(RevenueClaimStatus.IssueReview, result.Status);
        Assert.Equal(
            new[] { "unmatched_remittance", "unmatched" },
            result.Reasons);
    }

    [Fact]
    public void Reversal_requires_paid_or_partial_claim_and_preserves_history()
    {
        var submitted = AcceptedClaim().Submit("SUB-1", At(13));

        Assert.Throws<InvalidOperationException>(() =>
            submitted.Reverse("EVIDENCE", "reason", At(14)));

        var paid = submitted.RecordRemittance(
            "REMIT-1",
            submitted.CalculatedAmount,
            "EVIDENCE",
            At(14));

        Assert.Throws<ArgumentException>(() =>
            paid.Reverse(" ", "reason", At(15)));

        Assert.Throws<ArgumentException>(() =>
            paid.Reverse("EVIDENCE", " ", At(15)));

        Assert.Throws<InvalidOperationException>(() =>
            paid.Reverse("EVIDENCE", "reason", At(13)));

        var reversed = paid.Reverse(
            "REVERSAL-EVIDENCE",
            "duplicate payment",
            At(15));

        Assert.Equal(RevenueClaimStatus.Reversed, reversed.Status);
        Assert.Equal(paid.CalculatedAmount, reversed.CalculatedAmount);
        Assert.Equal(paid.RemittedAmount, reversed.RemittedAmount);
    }

    [Fact]
    public void Correction_requires_valid_lineage_amount_and_evidence()
    {
        var paid = AcceptedClaim()
            .Submit("SUB-1", At(13))
            .RecordRemittance("REMIT-1", 76.36m, "EVIDENCE", At(14));

        Assert.Throws<ArgumentException>(() =>
            paid.CreateCorrection(" ", 10m, "EVIDENCE", At(15)));

        Assert.Throws<ArgumentException>(() =>
            paid.CreateCorrection("CLAIM-2", 10m, " ", At(15)));

        Assert.Throws<InvalidOperationException>(() =>
            paid.CreateCorrection("CLAIM-1", 10m, "EVIDENCE", At(15)));

        Assert.Throws<InvalidOperationException>(() =>
            paid.CreateCorrection("CLAIM-2", -1m, "EVIDENCE", At(15)));

        Assert.Throws<InvalidOperationException>(() =>
            paid.CreateCorrection("CLAIM-2", 76.37m, "EVIDENCE", At(15)));

        Assert.Throws<InvalidOperationException>(() =>
            paid.CreateCorrection("CLAIM-2", 10m, "EVIDENCE", At(12)));

        var correction = paid.CreateCorrection(
            "CLAIM-2",
            10m,
            "CORRECTION-EVIDENCE",
            At(15));

        Assert.Equal("CLAIM-1", correction.PreviousClaimId);
        Assert.Equal(76.36m, correction.OriginalCalculatedAmount);
        Assert.Equal(10m, correction.CalculatedAmount);
        Assert.Equal(RevenueClaimStatus.CorrectionReview, correction.Status);
    }

    [Fact]
    public void Issue_closure_requires_reconciliation_when_required()
    {
        var partial = AcceptedClaim()
            .Submit("SUB-1", At(13))
            .RecordRemittance("REMIT-1", 10m, "EVIDENCE", At(14));

        Assert.Throws<InvalidOperationException>(() =>
            partial.CloseIssue("CLOSE", At(15)));

        Assert.Throws<ArgumentException>(() =>
            partial.ReconcileAdjustment(" ", At(15)));

        Assert.Throws<InvalidOperationException>(() =>
            partial.ReconcileAdjustment("ADJUST", At(13)));

        var reconciled = partial.ReconcileAdjustment("ADJUST", At(15));

        Assert.True(reconciled.AdjustmentReconciled);
        Assert.Equal(
            RevenueClaimStatus.Closed,
            reconciled.CloseIssue("CLOSE", At(16)).Status);
    }

    [Fact]
    public void Transfer_identity_and_required_outcomes_are_enforced()
    {
        Assert.Throws<ArgumentException>(() =>
            RevenueTransfer.Prepare(
                " ",
                "CASE-1",
                "CLAIM-1",
                "v1",
                "DEST",
                "ATTEMPT",
                At(1)));

        var prepared = RevenueTransfer.Prepare(
            "AGY-A",
            "CASE-1",
            "CLAIM-1",
            "v1",
            "DEST",
            "ATTEMPT",
            At(1));

        Assert.Throws<InvalidOperationException>(() =>
            prepared.Acknowledge("RECEIPT", At(2)));

        Assert.Throws<InvalidOperationException>(() =>
            prepared.Sent(At(0)));

        Assert.Throws<ArgumentException>(() =>
            prepared.Sent(At(2)).Acknowledge(" ", At(3)));

        Assert.Throws<ArgumentException>(() =>
            prepared.Sent(At(2)).Reject(" ", At(3)));

        Assert.Throws<ArgumentException>(() =>
            prepared.Sent(At(2)).MarkUncertain(" ", At(3)));
    }

    [Fact]
    public void Transfer_terminal_and_uncertain_states_cannot_be_overwritten()
    {
        var sent = SentTransfer();

        var received = sent.Acknowledge("RECEIPT-1", At(3));

        Assert.Throws<InvalidOperationException>(() =>
            received.Sent(At(4)));

        Assert.Throws<InvalidOperationException>(() =>
            received.Reject("late", At(4)));

        var rejected = SentTransfer().Reject("rejected", At(3));

        Assert.Throws<InvalidOperationException>(() =>
            rejected.Acknowledge("late", At(4)));

        var uncertain = SentTransfer().MarkUncertain("lost response", At(3));

        Assert.Throws<InvalidOperationException>(() =>
            uncertain.Sent(At(4)));

        Assert.Throws<ArgumentException>(() =>
            uncertain.Reconcile(" ", At(4)));

        Assert.Throws<InvalidOperationException>(() =>
            uncertain.Reconcile("RECEIPT-2", At(2)));

        Assert.Equal(
            RevenueTransferStatus.Received,
            uncertain.Reconcile("RECEIPT-2", At(4)).Status);
    }

    private static RevenueClaim SubmittedClaim() =>
        AcceptedClaim().Submit("SUB-1", At(13));

    private static RevenueClaim PaidClaim() =>
        SubmittedClaim().RecordRemittance(
            "REM-1", 76.36m, "REM-EVIDENCE", At(14));

    [Fact]
    public void Submitted_claim_requires_valid_state_and_chronology()
    {
        var received = RevenueClaim.Receive(Input()).Claim;

        var stateError = Assert.Throws<InvalidOperationException>(() =>
            received.Submit("SUB-1", At(13)));

        Assert.Contains(
            "Claim state",
            stateError.Message);

        var chronologyError = Assert.Throws<InvalidOperationException>(() =>
            SubmittedClaim().RecordResponse(
                RevenueClaimStatus.Accepted,
                "Accepted",
                At(12)));

        Assert.Equal(
            "Revenue operation moves backward in known time.",
            chronologyError.Message);
    }

    [Fact]
    public void Record_response_rejects_invalid_response_and_blank_reason()
    {
        var invalidResponse = Assert.Throws<ArgumentException>(() =>
            SubmittedClaim().RecordResponse(
                RevenueClaimStatus.IssueReview,
                "Invalid response",
                At(14)));

        Assert.Equal(
            "Claim response must be accepted, rejected or denied. (Parameter 'response')",
            invalidResponse.Message);

        var blankReason = Assert.Throws<ArgumentException>(() =>
            SubmittedClaim().RecordResponse(
                RevenueClaimStatus.Denied,
                " ",
                At(14)));

        Assert.Equal(
            "A response reason is required. (Parameter 'reason')",
            blankReason.Message);

        var denied = SubmittedClaim().RecordResponse(
            RevenueClaimStatus.Denied,
            "Denied by reviewer",
            At(14));

        Assert.Equal(RevenueClaimStatus.Denied, denied.Status);
        Assert.Equal(
            ["Denied by reviewer"],
            denied.Reasons);
    }

    [Fact]
    public void Lifecycle_remittance_requires_submission_and_valid_amount()
    {
        var noSubmission = Assert.Throws<InvalidOperationException>(() =>
            AcceptedClaim().RecordRemittance(
                "REM-1", 76.36m, "REM-EVIDENCE", At(13)));

        Assert.Equal(
            "Remittance requires a recorded submission.",
            noSubmission.Message);

        var invalidAmount = Assert.Throws<InvalidOperationException>(() =>
            SubmittedClaim().RecordRemittance(
                "REM-1", 76.37m, "REM-EVIDENCE", At(14)));

        Assert.Equal(
            "Remittance amount is invalid.",
            invalidAmount.Message);

        var partial = SubmittedClaim().RecordRemittance(
            "REM-1", 38.18m, "REM-EVIDENCE", At(14));

        Assert.Equal(RevenueClaimStatus.Partial, partial.Status);
        Assert.Equal(38.18m, partial.RemittedAmount);
        Assert.Equal(
            ["partial_remittance"],
            partial.Reasons);
    }

    [Fact]
    public void Unmatched_remittance_requires_identity_and_reason()
    {
        var blankReason = Assert.Throws<ArgumentException>(() =>
            SubmittedClaim().MarkUnmatchedRemittance(
                "REM-1", " ", At(14)));

        Assert.Equal(
            "An unmatched remittance reason is required. (Parameter 'reason')",
            blankReason.Message);

        var unmatched = SubmittedClaim().MarkUnmatchedRemittance(
            "REM-1",
            "Amount could not be matched.",
            At(14));

        Assert.Equal(
            RevenueClaimStatus.IssueReview,
            unmatched.Status);

        Assert.Equal(
            ["unmatched_remittance", "Amount could not be matched."],
            unmatched.Reasons);
    }

    [Fact]
    public void Reversal_requires_reason_and_records_evidence()
    {
        var blankReason = Assert.Throws<ArgumentException>(() =>
            PaidClaim().Reverse("REV-EVIDENCE", " ", At(15)));

        Assert.Equal(
            "A reversal reason is required. (Parameter 'reason')",
            blankReason.Message);

        var reversed = PaidClaim().Reverse(
            "REV-EVIDENCE",
            "Payment was reversed.",
            At(15));

        Assert.Equal(RevenueClaimStatus.Reversed, reversed.Status);
        Assert.Equal(
            "REV-EVIDENCE",
            reversed.CorrectionEvidenceId);
        Assert.Equal(
            ["Payment was reversed."],
            reversed.Reasons);
    }

    [Fact]
    public void Correction_accepts_equal_amount_but_rejects_duplicate_identity()
    {
        var paid = PaidClaim();

        var equalCorrection = paid.CreateCorrection(
            "CLAIM-2",
            paid.CalculatedAmount,
            "CORRECTION-EVIDENCE",
            At(15));

        Assert.Equal(
            RevenueClaimStatus.CorrectionReview,
            equalCorrection.Status);

        Assert.Equal(
            paid.ClaimId,
            equalCorrection.PreviousClaimId);

        Assert.Equal(
            paid.CalculatedAmount,
            equalCorrection.OriginalCalculatedAmount);

        var duplicate = Assert.Throws<InvalidOperationException>(() =>
            paid.CreateCorrection(
                paid.ClaimId,
                10m,
                "CORRECTION-EVIDENCE",
                At(15)));

        Assert.Equal(
            "Corrected amount is invalid.",
            duplicate.Message);
    }

    [Fact]
    public void Issue_closure_requires_reconciliation_and_records_final_state()
    {
        var partial = SubmittedClaim().RecordRemittance(
            "REM-1", 38.18m, "REM-EVIDENCE", At(14));

        var blocked = Assert.Throws<InvalidOperationException>(() =>
            partial.CloseIssue("CLOSE-EVIDENCE", At(15)));

        Assert.Equal(
            "Adjustment reconciliation is required before issue closure.",
            blocked.Message);

        var reconciled = partial.ReconcileAdjustment(
            "RECONCILIATION-EVIDENCE",
            At(15));

        Assert.True(reconciled.AdjustmentReconciled);
        Assert.Equal(
            "RECONCILIATION-EVIDENCE",
            reconciled.CorrectionEvidenceId);

        var closed = reconciled.CloseIssue(
            "CLOSE-EVIDENCE",
            At(16));

        Assert.Equal(RevenueClaimStatus.Closed, closed.Status);
        Assert.True(closed.AdjustmentReconciled);
        Assert.Empty(closed.Reasons);
        Assert.Equal(
            "CLOSE-EVIDENCE",
            closed.CorrectionEvidenceId);
    }}




