using EI.Data;

namespace EI.Agents;

public sealed class CoordinatorWorkspace(
    ScopedEventRepository repository)
{
    public Task<CoordinatorQueueSnapshot> ReadQueueAsync(
        CallContext context,
        CancellationToken ct = default) =>
        repository.ReadWorkQueueAsync(
            context.Require(ToolPurpose.Coordination),
            ct);

    public Task<CoordinatorCaseSnapshot> ReadCaseAsync(
        CallContext context,
        string caseId,
        CancellationToken ct = default) =>
        repository.ReadCoordinatorCaseAsync(
            context.Require(ToolPurpose.Coordination),
            caseId,
            ct);

    public Task<DocumentationResult> DocumentAsync(
        CallContext context,
        DocumentationCommand command,
        CancellationToken ct = default) =>
        DocumentationAgent.ExecuteAsync(
            repository, context, command, ct);

    public Task<TaskCloseResult> CloseTaskAsync(
        CallContext context,
        TaskCloseCommand command,
        CancellationToken ct = default) =>
        CaseTaskAgent.ExecuteAsync(
            repository, context, command, ct);

    public Task<StageReadResult> ReadStaffingAsync(
        CallContext context,
        string caseId,
        CancellationToken ct = default) =>
        repository.ReadOperationalStageAsync(
            context.Require(ToolPurpose.Coordination),
            "staffing",
            new StageReadCommand(caseId),
            ct);
}
