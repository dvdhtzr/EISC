using EI.Data;

namespace EI.Agents;

/// <summary>The values a biller may supply. Amounts are never among them.</summary>
public sealed record BillingActionInput(
    string? EvidenceId=null,string? NewLineId=null,string? Reason=null,string? ApprovalId=null,
    string? TransferAction=null,string? AttemptId=null,string? Destination=null);

public sealed class BillingWorkspace(ScopedRevenueRepository repository)
{
    public Task<object> ReadQueueAsync(
        CallContext context,CancellationToken ct = default) =>
        repository.ReadBillingQueueAsync(
            context.Require(ToolPurpose.Billing),ct);

    public Task<object> ReadLineAsync(
        CallContext context,string lineId,
        CancellationToken ct = default) =>
        repository.ReadBillingLineAsync(
            context.Require(ToolPurpose.Billing),lineId,ct);

    public Task<RevenueResult> CalculateDayAsync(
        CallContext context,string caseId,string serviceId,DateOnly day,
        string key,CancellationToken ct = default) =>
        repository.CalculateDayAsync(
            context.Require(ToolPurpose.Billing),caseId,serviceId,day,key,ct);

    public Task<object> ReadReviewAsync(
        CallContext context,string caseId,CancellationToken ct = default) =>
        repository.ReadBillingReviewAsync(
            context.Require(ToolPurpose.Audit),caseId,ct);

    public Task<object> ReadReviewQueueAsync(
        CallContext context,CancellationToken ct = default) =>
        repository.ReadBillingReviewQueueAsync(
            context.Require(ToolPurpose.Audit),ct);

    public Task<object> DecideAsync(
        CallContext context,BillingReviewCommand command,CancellationToken ct = default) =>
        repository.DecideBillingReviewAsync(
            context.Require(ToolPurpose.Audit),command,ct);

    public async Task<RevenueResult> ExecuteAsync(
        CallContext context,string lineId,string operation,
        int revision,string key,BillingActionInput input,CancellationToken ct = default)
    {
        if (operation is not (
            "refresh" or "validate" or "hold" or "release" or "correct" or
            "submit" or "post_payment" or "reconcile" or
            "transfer" or "reverse" or "close"))
            throw new ArgumentException("Unsupported billing action.");

        var identity = context.Require(ToolPurpose.Billing);
        var binding = await repository.ResolveBillingLineAsync(
            identity,lineId,ct);

        var command = new RevenueCommand(
            binding.CaseId,binding.ServiceId,binding.LineId,
            operation,revision,key,
            EvidenceId:input.EvidenceId,ApprovalId:input.ApprovalId,
            NewLineId:input.NewLineId,Reason:input.Reason);

        if (operation is "transfer" or "reverse" or "close")
            return await repository.ExecuteAfterSubmissionAsync(identity,command,
                operation=="transfer"
                    ? new RevenueTransferEntry(input.TransferAction ?? "",
                        input.AttemptId,input.Destination,input.Reason)
                    : null,ct);

        return operation=="refresh"
            ? await BillingAgent.ExecuteAsync(repository,context,command,ct)
            : await RevenueAgent.ExecuteAsync(repository,context,command,ct);
    }
}
