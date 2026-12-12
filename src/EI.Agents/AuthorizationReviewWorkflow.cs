using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

internal static class AuthorizationReviewWorkflow
{
    private sealed class ReviewExecutor<TInput,TOutput>
        : Executor<TInput,TOutput>
    {
        private readonly Func<
            TInput,
            CancellationToken,
            Task<TOutput>> _operation;

        internal ReviewExecutor(
            string id,
            Func<TInput,CancellationToken,Task<TOutput>>
                operation)
            : base(id)
        {
            _operation = operation;
        }

        public override async ValueTask<TOutput>
            HandleAsync(
                TInput message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _operation(message, cancellationToken);
    }

    internal static Task<TOutput> ExecuteAsync<TInput,TOutput>(
        string id,
        TInput command,
        Func<TInput,CancellationToken,Task<TOutput>>
            operation,
        CancellationToken ct)
        where TInput : notnull
        where TOutput : notnull
    {
        var executor =
            new ReviewExecutor<TInput,TOutput>(
                id, operation);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            TInput,TOutput>(
                workflow, command, ct);
    }
}