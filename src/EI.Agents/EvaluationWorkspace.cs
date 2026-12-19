using EI.Data;

namespace EI.Agents;

public sealed class EvaluationWorkspace(ScopedEventRepository repository)
{
    public Task<object> ReadQueueAsync(
        CallContext context,CancellationToken ct = default) =>
        repository.ReadEvaluationQueueAsync(
            context.Require(ToolPurpose.Evaluation),ct);

    public Task<object> ReadAsync(
        CallContext context,string caseId,
        CancellationToken ct = default) =>
        repository.ReadEvaluationAsync(
            context.Require(ToolPurpose.Evaluation),caseId,ct);

    public Task<EvaluationAssignmentResult> ClaimFollowupAsync(
        CallContext context,
        EvaluationAssignmentCommand command,
        CancellationToken ct = default) =>
        EvaluationAssignmentWorkflow.ExecuteAsync(
            repository,context,command,ct);

    public Task<EvaluationCompletionResult> CompleteFollowupAsync(
        CallContext context,
        EvaluationCompletionCommand command,
        CancellationToken ct = default) =>
        EvaluationCompletionWorkflow.ExecuteAsync(
            repository,context,command,ct);
}
