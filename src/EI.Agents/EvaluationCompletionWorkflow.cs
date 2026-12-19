using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

internal static class EvaluationCompletionWorkflow
{
    private sealed class CompletionExecutor
        : Executor<EvaluationCompletionCommand,EvaluationCompletionResult>
    {
        private readonly ScopedEventRepository _repository;
        private readonly RepositoryIdentity _identity;

        internal CompletionExecutor(
            ScopedEventRepository repository,CallContext context)
            : base("complete_evaluation_followup")
        {
            _repository = repository;
            _identity = context.Require(ToolPurpose.Evaluation);
        }

        public override async ValueTask<EvaluationCompletionResult>
            HandleAsync(
                EvaluationCompletionCommand message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _repository.CompleteEvaluationFollowupAsync(
                _identity,message,cancellationToken);
    }

    internal static Task<EvaluationCompletionResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        EvaluationCompletionCommand command,
        CancellationToken ct = default)
    {
        var executor = new CompletionExecutor(repository,context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            EvaluationCompletionCommand,EvaluationCompletionResult>(
                workflow,command,ct);
    }
}
