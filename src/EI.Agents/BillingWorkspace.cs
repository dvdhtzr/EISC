using EI.Data;

namespace EI.Agents;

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

    public async Task<RevenueResult> ExecuteAsync(
        CallContext context,string lineId,string operation,
        int revision,string key,string? evidenceId,
        string? newLineId,string? reason,CancellationToken ct = default)
    {
        if (operation is not (
            "refresh" or "validate" or "hold" or "release" or "correct"))
            throw new ArgumentException("Unsupported billing action.");

        var identity = context.Require(ToolPurpose.Billing);
        var binding = await repository.ResolveBillingLineAsync(
            identity,lineId,ct);

        var command = new RevenueCommand(
            binding.CaseId,binding.ServiceId,binding.LineId,
            operation,revision,key,
            EvidenceId:evidenceId,NewLineId:newLineId,Reason:reason);

        return operation=="refresh"
            ? await BillingAgent.ExecuteAsync(repository,context,command,ct)
            : await RevenueAgent.ExecuteAsync(repository,context,command,ct);
    }
}
