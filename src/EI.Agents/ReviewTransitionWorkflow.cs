using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

internal static class ReviewTransitionWorkflow
{
    private sealed class ActionExecutor
        : Executor<
            ReviewTransitionCommand,
            ReviewTransitionResult>
    {
        private readonly ScopedEventRepository _repository;
        private readonly RepositoryIdentity _identity;

        internal ActionExecutor(
            ScopedEventRepository repository,
            CallContext context,
            string agentName)
            : base(agentName)
        {
            _repository = repository;
            _identity = context.Require(
                ToolPurpose.Coordination);
        }

        public override async ValueTask<
            ReviewTransitionResult> HandleAsync(
                ReviewTransitionCommand message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _repository.ExecuteReviewTransitionAsync(
                _identity, message, cancellationToken);
    }

    internal static Task<ReviewTransitionResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        string agentName,
        ReviewTransitionCommand command,
        CancellationToken cancellationToken = default)
    {
        var executor = new ActionExecutor(
            repository, context, agentName);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            ReviewTransitionCommand, ReviewTransitionResult>(
                workflow, command, cancellationToken);
    }
}