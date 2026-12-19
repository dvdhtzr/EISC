using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

internal static class EvaluationAssignmentWorkflow
{
    private sealed class AssignmentExecutor
        : Executor<EvaluationAssignmentCommand,
            EvaluationAssignmentResult>
    {
        private readonly ScopedEventRepository _repository;
        private readonly RepositoryIdentity _identity;

        internal AssignmentExecutor(
            ScopedEventRepository repository,
            CallContext context)
            : base("claim_evaluation_followup")
        {
            _repository = repository;
            _identity = context.Require(
                ToolPurpose.Evaluation);
        }

        public override async ValueTask<EvaluationAssignmentResult>
            HandleAsync(
                EvaluationAssignmentCommand message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _repository.ClaimEvaluationFollowupAsync(
                _identity,message,cancellationToken);
    }

    internal static Task<EvaluationAssignmentResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        EvaluationAssignmentCommand command,
        CancellationToken ct = default)
    {
        var executor = new AssignmentExecutor(
            repository,context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            EvaluationAssignmentCommand,
            EvaluationAssignmentResult>(
                workflow,command,ct);
    }
}
