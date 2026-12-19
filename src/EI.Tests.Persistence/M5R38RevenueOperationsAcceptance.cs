using EI.Rules;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static Task VerifyM5R38RevenueOperationsAsync()
    {
        var input = new RevenueClaimInput(
            "AGY-A", "M5-R38-CASE", "M5-R38-SERVICE", "M5-R38-CLAIM",
            RevenueActivity.Coordination, RevenueUnitBasis.CoordinationMinutes,
            new DateOnly(2026, 12, 19), 2,
            new RevenueRateEvidence(
                "M5-R38-RATE", 1, new DateOnly(2026, 1, 1), null,
                "USD", 38.18m, true, "M5-R38-RATE-EVIDENCE"),
            [new RevenueRateModifier("STANDARD", 1m, true)],
            new RevenueEligibilityEvidence(
                true, true, true, true, true, true, true, true,
                true, false, "M5-R38-CLAIM-EVIDENCE"),
            new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));

        var received = RevenueClaim.Receive(input);
        Check(received.Claim.Status == RevenueClaimStatus.Received &&
              received.Claim.CalculatedAmount == 76.36m,
              "R3.8 activity calculation failed.");

        var evaluation = RevenueClaim.Receive(input with
        {
            ClaimId = "M5-R38-EVALUATION",
            Activity = RevenueActivity.Evaluation,
            UnitBasis = RevenueUnitBasis.CoordinationMinutes
        });
        Check(evaluation.Reasons.Contains("evaluation_cannot_use_sc_minutes"),
            "Evaluation accepted service-coordination minute arithmetic.");
        Console.WriteLine("M5_R38_ACTIVITY_BOUNDARY_PASS");

        var accepted = received.Claim.Review().Claim;
        Check(accepted.Status == RevenueClaimStatus.Accepted,
            "R3.8 evidence gate rejected a complete synthetic claim.");
        Console.WriteLine("M5_R38_EVIDENCE_GATE_PASS");

        var partial = accepted
            .Submit("M5-R38-SUBMISSION", At(13))
            .RecordRemittance("M5-R38-REMITTANCE", 19.09m,
                "M5-R38-REMITTANCE-EVIDENCE", At(14));
        Check(partial.Status == RevenueClaimStatus.Partial &&
              partial.RemittedAmount == 19.09m,
            "R3.8 partial remittance was not retained.");

        var reconciled = partial.ReconcileAdjustment(
            "M5-R38-ADJUSTMENT-EVIDENCE", At(15));
        Check(reconciled.CloseIssue("M5-R38-CLOSE-EVIDENCE", At(16)).Status ==
              RevenueClaimStatus.Closed,
            "R3.8 adjustment reconciliation did not precede closure.");
        Console.WriteLine("M5_R38_REMITTANCE_RECONCILIATION_PASS");

        var paid = accepted
            .Submit("M5-R38-PAID-SUBMISSION", At(17))
            .RecordRemittance("M5-R38-PAID-REMITTANCE", 76.36m,
                "M5-R38-PAID-EVIDENCE", At(18));
        var reversed = paid.Reverse(
            "M5-R38-REVERSAL-EVIDENCE", "synthetic review", At(19));
        Check(reversed.Status == RevenueClaimStatus.Reversed &&
              reversed.CalculatedAmount == 76.36m &&
              reversed.RemittedAmount == 76.36m,
            "R3.8 reversal changed original financial history.");
        Console.WriteLine("M5_R38_REVERSAL_HISTORY_PASS");

        var transfer = RevenueTransfer.Prepare(
                "AGY-A", "M5-R38-CASE", "M5-R38-CLAIM", "v1",
                "manual-destination", "M5-R38-ATTEMPT", At(20))
            .Sent(At(21))
            .MarkUncertain("synthetic response loss", At(22));
        Check(transfer.Status == RevenueTransferStatus.ReconciliationRequired,
            "R3.8 uncertain transfer was not held for reconciliation.");
        Check(transfer.Reconcile("M5-R38-RECEIPT", At(23)).Status ==
              RevenueTransferStatus.Received,
            "R3.8 uncertain transfer did not reconcile by receipt.");
        Console.WriteLine("M5_R38_UNCERTAIN_TRANSFER_PASS");

        return Task.CompletedTask;
    }

    private static DateTimeOffset At(int hour) =>
        new(2026, 12, 19, hour, 0, 0, TimeSpan.Zero);
}
