using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

internal static class StageTaskWorkflow
{
    private sealed class TaskExecutor
        : Executor<StageTaskCommand, StageTaskResult>
    {
        private readonly ScopedEventRepository _repository;
        private readonly RepositoryIdentity _identity;
        private readonly string _operation;

        internal TaskExecutor(
            ScopedEventRepository repository,
            CallContext context,
            string operation)
            : base(operation)
        {
            _repository = repository;
            _identity = context.Require(
                ToolPurpose.Coordination);
            _operation = operation;
        }

        public override async ValueTask<StageTaskResult>
            HandleAsync(
                StageTaskCommand message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _repository.ScheduleStageTasksAsync(
                _identity,
                _operation,
                message,
                cancellationToken);
    }

    internal static Task<StageTaskResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        string operation,
        StageTaskCommand command,
        CancellationToken cancellationToken = default)
    {
        var executor = new TaskExecutor(
            repository, context, operation);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            StageTaskCommand, StageTaskResult>(
                workflow,
                command,
                cancellationToken);
    }
}