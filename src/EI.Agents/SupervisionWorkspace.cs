using EI.Data;

namespace EI.Agents;

public sealed class SupervisionWorkspace(ScopedEventRepository repository)
{
    public Task<SupervisionSnapshot> ReadAsync(CallContext context,CancellationToken ct=default) =>
        repository.ReadSupervisionQueueAsync(context.Require(ToolPurpose.Audit),ct);

    public Task<string> ReadCaseAsync(CallContext context,string caseId,CancellationToken ct=default) =>
        repository.ReadSupervisionCaseAsync(context.Require(ToolPurpose.Audit),caseId,ct);

    public Task<string> AssignAsync(CallContext context,SupervisionAssignCommand command,
        CancellationToken ct=default) =>
        repository.AssignSupervisedCaseAsync(context.Require(ToolPurpose.Audit),command,ct);

    public Task<string> EndCoverageAsync(CallContext context,string caseId,string proposalId,
        CancellationToken ct=default) =>
        repository.EndSupervisedCoverageAsync(context.Require(ToolPurpose.Audit),caseId,proposalId,ct);
}
