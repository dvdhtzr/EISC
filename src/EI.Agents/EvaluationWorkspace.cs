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
}
