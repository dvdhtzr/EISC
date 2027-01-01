using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Integration;

// What happens to a claim after its submission.
public sealed partial class M3RevenueScenarios
{
    private static readonly DateTimeOffset Later = At("2026-10-27T15:00:00Z");

    private static RevenueLine Reconciling(decimal paid)
    {
        var line = Submitted();
        return line.PostPayment(PaymentFor(line, paid)).Line.Reconcile(At("2026-10-27T14:30:00Z"));
    }

    private static RevenueTransferRequest Transfer(RevenueLine line, RevenueTransferAction action,
        string attempt = "ATTEMPT-1", int minute = 0) =>
        new(line.Scope, action, attempt,
            action == RevenueTransferAction.Send ? "Synthetic portal" : null,
            action == RevenueTransferAction.Send ? null : "Synthetic outcome", Later.AddMinutes(minute));

    private static RevenueReversalRequest Reversal(RevenueLine line, decimal amount, string id = "REVERSAL-1") =>
        new(line.Scope, line.Submission!.Request.SubmissionId, id, amount, "Synthetic overpayment",
            "REVERSAL-EVIDENCE", true, At("2026-10-27T14:45:00Z"), Later);

    private static RevenueResolution Resolution(RevenueLine line, string disposition = "difference_accepted") =>
        new(line.Scope, line.Revision, disposition, "Synthetic decision", "DECISION-EVIDENCE", true, Later);

    // A received delivery is followed by a new one only after the correction of the payer's rejection or denial.
    [Fact]
    public void A_received_delivery_is_repeated_only_after_a_correction()
    {
        var line = Submitted();
        line = line.RecordTransfer(Transfer(line, RevenueTransferAction.Send));
        var uncertain = line.RecordTransfer(Transfer(line, RevenueTransferAction.Uncertain, minute: 1));
        Assert.Throws<InvalidOperationException>(() => uncertain.RecordTransfer(
            Transfer(line, RevenueTransferAction.Send, "ATTEMPT-2", 2) with { AfterCorrection = true }));

        var received = line.RecordTransfer(Transfer(line, RevenueTransferAction.Received, minute: 1));
        Assert.Throws<InvalidOperationException>(() =>
            received.RecordTransfer(Transfer(line, RevenueTransferAction.Send, "ATTEMPT-2", 2)));
        var again = received.RecordTransfer(
            Transfer(line, RevenueTransferAction.Send, "ATTEMPT-2", 2) with { AfterCorrection = true });
        Assert.Equal([RevenueTransferStatus.Received, RevenueTransferStatus.Sent], again.Transfers.Select(t => t.Status));
        Assert.Equal(line.State, again.State);
    }

    [Fact]
    public void A_delivery_changes_neither_the_state_nor_the_amounts()
    {
        var line = Reconciling(19.09m);
        var sent = line.RecordTransfer(Transfer(line, RevenueTransferAction.Send));

        Assert.Equal(line.State, sent.State);
        Assert.Equal(line.HoldReasons, sent.HoldReasons);
        Assert.Equal(line.ReconciliationDifference, sent.ReconciliationDifference);
        Assert.Equal(line.Revision + 1, sent.Revision);
        Assert.Empty(line.Transfers);
        var attempt = Assert.Single(sent.Transfers);
        Assert.Equal(RevenueTransferStatus.Sent, attempt.Status);
        Assert.Equal("Synthetic portal", attempt.DestinationReference);
        Assert.Equal("SYNTHETIC-SUBMISSION", attempt.ContentVersion);
        Assert.Equal("L01", attempt.ClaimId);
    }

    [Theory]
    [InlineData(RevenueTransferAction.Received, RevenueTransferStatus.Received)]
    [InlineData(RevenueTransferAction.Rejected, RevenueTransferStatus.Rejected)]
    [InlineData(RevenueTransferAction.Uncertain, RevenueTransferStatus.ReconciliationRequired)]
    public void Only_a_rejected_delivery_can_be_repeated(
        RevenueTransferAction outcome, RevenueTransferStatus status)
    {
        var line = Submitted();
        line = line.RecordTransfer(Transfer(line, RevenueTransferAction.Send));
        Assert.Throws<InvalidOperationException>(() =>
            line.RecordTransfer(Transfer(line, RevenueTransferAction.Send, "ATTEMPT-2")));

        var settled = line.RecordTransfer(Transfer(line, outcome, minute: 1));
        Assert.Equal(status, Assert.Single(settled.Transfers).Status);

        if (outcome != RevenueTransferAction.Rejected)
        {
            Assert.Throws<InvalidOperationException>(() =>
                settled.RecordTransfer(Transfer(line, RevenueTransferAction.Send, "ATTEMPT-2", 2)));
            return;
        }

        Assert.Throws<InvalidOperationException>(() =>
            settled.RecordTransfer(Transfer(line, RevenueTransferAction.Send, minute: 2)));
        var again = settled.RecordTransfer(Transfer(line, RevenueTransferAction.Send, "ATTEMPT-2", 2));
        Assert.Equal(["ATTEMPT-1", "ATTEMPT-2"], again.Transfers.Select(t => t.AttemptId));
        Assert.Equal(RevenueTransferStatus.Rejected, again.Transfers[0].Status);
        Assert.Throws<InvalidOperationException>(() =>
            again.RecordTransfer(Transfer(line, RevenueTransferAction.Received, minute: 3)));
    }

    [Theory]
    [InlineData(RevenueTransferAction.Received, RevenueTransferStatus.Received)]
    [InlineData(RevenueTransferAction.Rejected, RevenueTransferStatus.Rejected)]
    public void An_uncertain_delivery_can_be_settled_either_way(
        RevenueTransferAction outcome, RevenueTransferStatus status)
    {
        var line = Submitted();
        line = line.RecordTransfer(Transfer(line, RevenueTransferAction.Send));
        line = line.RecordTransfer(Transfer(line, RevenueTransferAction.Uncertain, minute: 1));
        line = line.RecordTransfer(Transfer(line, outcome, minute: 2));
        Assert.Equal(status, Assert.Single(line.Transfers).Status);
        Assert.Equal(RevenueState.Submitted, line.State);
    }

    [Fact]
    public void A_delivery_needs_a_submitted_claim_and_an_open_attempt()
    {
        var released = Released();
        Assert.Throws<InvalidOperationException>(() =>
            released.RecordTransfer(Transfer(released, RevenueTransferAction.Send)));

        var line = Submitted();
        Assert.Throws<InvalidOperationException>(() =>
            line.RecordTransfer(Transfer(line, RevenueTransferAction.Received)));
        Assert.Throws<ArgumentException>(() => line.RecordTransfer(
            Transfer(line, RevenueTransferAction.Send) with { Scope = line.Scope with { LineId = "OTHER" } }));
        Assert.Throws<InvalidOperationException>(() => line.RecordTransfer(
            Transfer(line, RevenueTransferAction.Send) with { KnownAt = line.LastKnownAt.AddTicks(-1) }));
        var sent = line.RecordTransfer(Transfer(line, RevenueTransferAction.Send));
        Assert.Throws<ArgumentException>(() =>
            sent.RecordTransfer(Transfer(line, (RevenueTransferAction)99)));
    }

    [Fact]
    public void A_reversal_keeps_the_payment_and_can_settle_an_overpayment()
    {
        var line = Reconciling(40m);
        Assert.Equal(-1.82m, line.ReconciliationDifference);
        Assert.Throws<InvalidOperationException>(() => line.Reconcile(Later));

        var reversed = line.Reverse(Reversal(line, 1.82m));
        Assert.Equal(RevenueState.ReconciliationReview, reversed.State);
        Assert.Equal(["payment_reversed"], reversed.HoldReasons);
        Assert.Equal(40m, reversed.PaidAmount);
        Assert.Equal(1.82m, reversed.ReversedAmount);
        Assert.Equal(38.18m, reversed.NetPaidAmount);
        Assert.Equal(0m, reversed.ReconciliationDifference);
        Assert.Empty(line.Reversals);

        var reconciled = reversed.Reconcile(Later);
        Assert.Equal(RevenueState.Reconciled, reconciled.State);
        Assert.Empty(reconciled.HoldReasons);
    }

    [Fact]
    public void A_full_reversal_reopens_a_reconciled_claim()
    {
        var line = Reconciling(38.18m);
        Assert.Equal(RevenueState.Reconciled, line.State);
        var reversed = line.Reverse(Reversal(line, 38.18m));
        Assert.Equal(38.18m, reversed.ReconciliationDifference);
        Assert.Throws<InvalidOperationException>(() => reversed.Reconcile(Later));
        Assert.Throws<InvalidOperationException>(() => reversed.Reverse(Reversal(line, 0.01m, "REVERSAL-2")));
    }

    [Fact]
    public void An_unsupported_reversal_is_refused()
    {
        var line = Reconciling(38.18m);
        var valid = Reversal(line, 10m);
        foreach (var request in new[]
        {
            valid with { EvidenceVerified = false },
            valid with { EvidenceId = " " },
            valid with { SubmissionId = "OTHER" },
            valid with { Amount = 0m },
            valid with { Amount = -1m },
            valid with { Amount = 1.001m },
            valid with { Amount = 38.19m },
            valid with { EffectiveAt = Later.AddTicks(1) },
            valid with { EffectiveAt = At("2026-10-27T13:59:59Z") },
            valid with { KnownAt = line.LastKnownAt.AddTicks(-1) }
        })
            Assert.Throws<InvalidOperationException>(() => line.Reverse(request));

        Assert.Throws<ArgumentException>(() => line.Reverse(valid with { Reason = " " }));
        Assert.Throws<ArgumentException>(() => line.Reverse(valid with { ReversalId = "" }));
        Assert.Throws<ArgumentException>(() => line.Reverse(valid with { Scope = valid.Scope with { CaseId = "X" } }));
        Assert.Throws<InvalidOperationException>(() => Released().Reverse(valid));

        var once = line.Reverse(valid);
        Assert.Throws<InvalidOperationException>(() => once.Reverse(valid));
        Assert.Equal(20m, once.Reverse(valid with { ReversalId = "REVERSAL-2" }).ReversedAmount);
    }

    [Theory]
    [InlineData("difference_accepted")]
    [InlineData("settled_with_payer")]
    public void A_reviewed_difference_can_be_closed(string disposition)
    {
        var line = Reconciling(19.09m);
        var closed = line.Close(Resolution(line, disposition));
        Assert.Equal(RevenueState.Closed, closed.State);
        Assert.Equal(disposition, closed.Resolution!.Disposition);
        Assert.Equal(19.09m, closed.ReconciliationDifference);
        Assert.Empty(closed.HoldReasons);
        Assert.Null(line.Resolution);

        // Money that arrives later opens the claim again.
        var paid = closed.PostPayment(PaymentFor(closed, 19.09m) with
        {
            RemittanceId = "SECOND", IdempotencyKey = "SECOND-KEY", KnownAt = Later
        }).Line;
        Assert.Null(paid.Resolution);
        Assert.Equal(RevenueState.Reconciled, paid.Reconcile(Later).State);
        Assert.Null(closed.Reverse(Reversal(closed, 1m)).Resolution);
    }

    [Fact]
    public void Closing_needs_a_decision_on_the_current_revision()
    {
        var line = Reconciling(19.09m);
        var valid = Resolution(line);
        foreach (var decision in new[]
        {
            valid with { ReviewedRevision = line.Revision - 1 },
            valid with { EvidenceVerified = false },
            valid with { EvidenceId = "" }
        })
            Assert.Throws<InvalidOperationException>(() => line.Close(decision));

        Assert.Throws<ArgumentException>(() => line.Close(valid with { Disposition = "other" }));
        Assert.Throws<ArgumentException>(() => line.Close(valid with { Reason = "" }));
        Assert.Throws<ArgumentException>(() => line.Close(valid with { Scope = valid.Scope with { AgencyId = "X" } }));
        var settled = Reconciling(38.18m);
        Assert.Throws<InvalidOperationException>(() => settled.Close(Resolution(settled)));
    }

    [Fact]
    public void A_correction_reviewed_after_recording_binds_the_author()
    {
        var line = Paid().Reverse(Reversal(Paid(), 8.18m));
        var original = CorrectionFor(line, out var kind);
        var calculation = M3BillingScenarios.CorrectedCalculation(original, kind);
        var corrected = calculation.SourceSnapshot.Events.Single(e => e.Id == original.CorrectedEventId);
        var stamp = new RecordStamp(line.Scope.AgencyId, calculation.KnownAsOf > Later ? calculation.KnownAsOf : Later, "BILLER-001");

        // The reviewer names their own reference, not the recorded document.
        var reviewed = original with
        {
            EvidenceId = "REVIEW-REFERENCE", ReviewedAfterRecording = true, SignerId = corrected.AuthorId,
            KnownAt = calculation.KnownAsOf
        };
        var next = line.CreateCorrection("L02", calculation, reviewed, stamp);
        Assert.Equal(RevenueState.CorrectionReview, next.State);
        Assert.Equal(30m, next.Correction!.OriginalPaidAmount);

        Assert.Throws<InvalidOperationException>(() => line.CreateCorrection("L02", calculation,
            reviewed with { SignerId = "SOMEONE-ELSE" }, stamp));
        Assert.Throws<InvalidOperationException>(() => line.CreateCorrection("L02", calculation,
            reviewed with { ReviewedAfterRecording = false }, stamp));

        // It can be closed, but it holds no claim of its own.
        var closed = next.Close(Resolution(next, "settled_with_payer") with { KnownAt = stamp.CreatedAt });
        Assert.Equal(RevenueState.Closed, closed.State);
        Assert.Throws<InvalidOperationException>(() => closed.RecordTransfer(
            Transfer(closed, RevenueTransferAction.Send) with { KnownAt = stamp.CreatedAt }));
        Assert.Throws<InvalidOperationException>(() =>
            closed.CreateCorrection("L03", calculation, reviewed with { Scope = closed.Scope }, stamp));
    }
}
