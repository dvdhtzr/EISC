using EI.Rules;

namespace EI.Data;

/// <summary>One manual delivery attempt of a claim, or its outcome.</summary>
public sealed record RevenueTransferEntry(
    string Action, string? AttemptId, string? Destination, string? Detail);

public sealed partial class ScopedRevenueRepository
{
    private const int DetailLimit = 500;

    /// <summary>
    /// Records what happened to a claim after its submission. These steps are
    /// separate from the locked revenue tool contract.
    /// </summary>
    public Task<RevenueResult> ExecuteAfterSubmissionAsync(
        RepositoryIdentity identity, RevenueCommand command,
        RevenueTransferEntry? transfer, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Operation is not ("transfer" or "reverse" or "close") ||
            (command.Operation == "transfer") != (transfer is not null))
            throw new ArgumentException("Unsupported revenue operation.");

        return ExecuteCoreAsync(identity, command, true, ct, transfer);
    }

    private static string Limited(string? value, int limit) =>
        string.IsNullOrWhiteSpace(value) || value.Length > limit ||
        value.Any(char.IsControl)
            ? throw new ArgumentException("A short text value is required.")
            : value.Trim();

    private static async Task<(RevenueLine Next, Step Step)> ApplyAfterSubmission(
        Session s, RevenueLine line, RevenueCommand command,
        RevenueTransferEntry? transfer)
    {
        if (command.Operation == "transfer")
        {
            var action = transfer!.Action switch
            {
                "send" => RevenueTransferAction.Send,
                "received" => RevenueTransferAction.Received,
                "rejected" => RevenueTransferAction.Rejected,
                "uncertain" => RevenueTransferAction.Uncertain,
                _ => throw new ArgumentException("Unsupported transfer action.")
            };
            var send = action == RevenueTransferAction.Send;

            // After the payer rejected or denied a received delivery, it is sent again only once the correction
            // is recorded.
            var resend = send && line.Transfers.Count != 0
                ? (await Outcomes(s, line)).GetProperty("resend") : default;
            if (resend.ValueKind == System.Text.Json.JsonValueKind.String && resend.GetString() == "blocked")
                throw new OperationConflictException("payer_outcome_uncorrected",
                    "The payer's rejection or denial has no recorded correction.");
            var corrected = resend.ValueKind == System.Text.Json.JsonValueKind.String &&
                resend.GetString() == "corrected";

            var request = new RevenueTransferRequest(
                line.Scope, action,
                Limited(transfer.AttemptId, 200),
                send ? Limited(transfer.Destination, 200) : null,
                send ? null : Limited(transfer.Detail, DetailLimit),
                s.Now, corrected);

            if (send && !corrected && line.Transfers.Count != 0 &&
                line.Transfers[^1].Status != RevenueTransferStatus.Rejected)
                throw new OperationConflictException("billing_attempt_unresolved",
                    "The previous attempt has no rejection.");

            return (line.RecordTransfer(request),
                new Step("transfer", s.Now, Transfer: request));
        }

        var evidence = await EvidenceFor(
            s, command.CaseId, command.ServiceId);

        if (command.Operation == "reverse")
        {
            var item = RequireEvidence(evidence, command.EvidenceId, "reversal");
            var p = item.Payload;

            var request = new RevenueReversalRequest(
                line.Scope,
                Text(p, "submissionId"),
                Text(p, "reversalId"),
                p.GetProperty("amount").GetDecimal(),
                Text(p, "reason"),
                item.Id,
                Text(p, "lineId") == line.Id && Flag(p, "verified"),
                item.EffectiveAt,
                s.Now);

            if (await s.Scalar(
                    """
                    SELECT EXISTS (
                        SELECT 1 FROM revenue_revision
                        WHERE operation = 'reverse'
                          AND input_json->'reversal'->>'reversalId' = @id
                          AND line_id <> @line)
                    """,
                    ("id", request.ReversalId), ("line", line.Id)) is true)
                throw new OperationConflictException("billing_reference_used",
                    "Reversal identity belongs to another line.");

            return (line.Reverse(request),
                new Step("reverse", s.Now, Reversal: request));
        }

        var decision = RequireEvidence(evidence, command.EvidenceId, "adjustment");

        var resolution = new RevenueResolution(
            line.Scope,
            decision.Payload.GetProperty("revision").GetInt32(),
            Text(decision.Payload, "disposition"),
            Text(decision.Payload, "reason"),
            decision.Id,
            Text(decision.Payload, "lineId") == line.Id &&
                Flag(decision.Payload, "approved"),
            s.Now);

        if (resolution.ReviewedRevision != line.Revision)
            throw new OperationConflictException("billing_decision_outdated",
                "The line changed after the supervisor's decision.");

        return (line.Close(resolution),
            new Step("close", s.Now, Resolution: resolution));
    }
}
