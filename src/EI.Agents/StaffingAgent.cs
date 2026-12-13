using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class StaffingAgent : CaseStageAgent
{
    internal StaffingAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base(
            "StaffingAgent",
            "staffing",
            repository,
            context)
    {
    }

    private sealed class StaffingWriteExecutor
        : Executor<
            StaffingActionCommand,
            StaffingActionResult>
    {
        private readonly ScopedEventRepository _repository;
        private readonly RepositoryIdentity _identity;

        internal StaffingWriteExecutor(
            ScopedEventRepository repository,
            CallContext context)
            : base("StaffingWriteExecutor")
        {
            _repository = repository;
            _identity = context.Require(
                ToolPurpose.Coordination);
        }

        public override async ValueTask<
            StaffingActionResult> HandleAsync(
                StaffingActionCommand message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _repository.ExecuteStaffingActionAsync(
                _identity,
                message,
                cancellationToken);
    }

    public static Task<StaffingActionResult>
        ExecuteWriteAsync(
            ScopedEventRepository repository,
            CallContext context,
            StaffingActionCommand command,
            CancellationToken cancellationToken = default)
    {
        var executor = new StaffingWriteExecutor(
            repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            StaffingActionCommand, StaffingActionResult>(
                workflow,
                command,
                cancellationToken);
    }
}