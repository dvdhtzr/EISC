using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5RevenueOperationsRuleTests
{
    private static RevenueClaimInput Input(
        RevenueActivity activity = RevenueActivity.Coordination,
        RevenueUnitBasis basis = RevenueUnitBasis.CoordinationMinutes,
        bool timely = true) =>
        new(
            "AGY-A", "CASE-1", "SERVICE-1", "CLAIM-1", activity, basis,
            new DateOnly(2026, 12, 19), 2,
            new("RATE-1", 1, new(2026, 1, 1), null, "USD", 38.18m, true, "RATE-EVIDENCE"),
            [new RevenueRateModifier("STANDARD", 1m, true)],
            new(true, true, true, true, true, true, true, true, timely, false, "CLAIM-EVIDENCE"),
            new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Coordination_claim_calculates_from_verified_rate_and_units()
    {
        var received = RevenueClaim.Receive(Input());

        Assert.Equal(76.36m, received.Claim.CalculatedAmount);
        Assert.Equal(RevenueClaimStatus.Received, received.Claim.Status);
        Assert.Empty(received.Reasons);
        Assert.Equal(RevenueClaimStatus.Accepted, received.Claim.Review().Claim.Status);
    }

    [Fact]
    public void Evaluation_cannot_reuse_coordination_minute_arithmetic()
    {
        var result = RevenueClaim.Receive(Input(RevenueActivity.Evaluation, RevenueUnitBasis.CoordinationMinutes));

        Assert.Contains("evaluation_cannot_use_sc_minutes", result.Reasons);
        Assert.Equal(RevenueClaimStatus.IssueReview, result.Claim.Status);
    }

    [Fact]
    public void Untimely_filing_requires_documented_exception_review()
    {
        var result = RevenueClaim.Receive(Input(timely: false));

        Assert.Contains("timely_filing_exception_review_required", result.Reasons);
    }

    [Fact]
    public void Partial_remittance_requires_reconciliation_before_issue_closure()
    {
        var claim = RevenueClaim.Receive(Input()).Claim.Review().Claim.Submit("SUB-1", At(13));
        var partial = claim.RecordRemittance("REMIT-1", 19.09m, "REMIT-EVIDENCE", At(14));

        Assert.Equal(RevenueClaimStatus.Partial, partial.Status);
        Assert.Throws<InvalidOperationException>(() =>
            partial.CloseIssue("CLOSE-EVIDENCE", At(15)));

        var reconciled = partial.ReconcileAdjustment("ADJUSTMENT-EVIDENCE", At(16));
        Assert.Equal(RevenueClaimStatus.Closed, reconciled.CloseIssue("CLOSE-EVIDENCE", At(17)).Status);
    }

    [Fact]
    public void Paid_claim_can_be_reversed_but_original_amount_remains_visible()
    {
        var claim = RevenueClaim.Receive(Input()).Claim.Review().Claim.Submit("SUB-1", At(13));
        var paid = claim.RecordRemittance("REMIT-1", 76.36m, "REMIT-EVIDENCE", At(14));
        var reversed = paid.Reverse("REVERSAL-EVIDENCE", "duplicate external payment", At(15));

        Assert.Equal(RevenueClaimStatus.Reversed, reversed.Status);
        Assert.Equal(76.36m, reversed.CalculatedAmount);
        Assert.Equal(76.36m, reversed.RemittedAmount);
    }

    [Fact]
    public void Correction_is_a_separate_line_and_preserves_original_amount()
    {
        var original = RevenueClaim.Receive(Input()).Claim.Review().Claim.Submit("SUB-1", At(13));
        original = original.RecordRemittance("REMIT-1", 76.36m, "REMIT-EVIDENCE", At(14));

        var correction = original.CreateCorrection("CLAIM-1-CORRECTION", 19.09m, "CORRECTION-EVIDENCE", At(15));

        Assert.Equal("CLAIM-1", correction.PreviousClaimId);
        Assert.Equal(76.36m, correction.OriginalCalculatedAmount);
        Assert.Equal(19.09m, correction.CalculatedAmount);
        Assert.Equal(76.36m, original.CalculatedAmount);
    }

    [Fact]
    public void Uncertain_manual_transfer_cannot_be_retried_blindly()
    {
        var transfer = RevenueTransfer.Prepare("AGY-A", "CASE-1", "CLAIM-1", "v1", "MANUAL-DEST", "ATTEMPT-1", At(1))
            .Sent(At(2))
            .MarkUncertain("destination response lost", At(3));

        Assert.Equal(RevenueTransferStatus.ReconciliationRequired, transfer.Status);
        Assert.Throws<InvalidOperationException>(() => transfer.Sent(At(4)));
        Assert.Equal(RevenueTransferStatus.Received, transfer.Reconcile("RECEIPT-1", At(5)).Status);
    }

    private static DateTimeOffset At(int hour) =>
        new(2026, 12, 19, hour, 0, 0, TimeSpan.Zero);
}
