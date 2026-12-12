using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class CaseTaskAgent
    : Executor<TaskCloseCommand, TaskCloseResult>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;

    private CaseTaskAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base("CaseTaskAgent")
    {
        _repository = repository;
        _identity = context.Require(
            ToolPurpose.Coordination);
    }

    public override async ValueTask<TaskCloseResult> HandleAsync(
        TaskCloseCommand message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default) =>
        await _repository.CloseFollowupAsync(
            _identity, message, cancellationToken);

    public static Task<TaskCloseResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        TaskCloseCommand command,
        CancellationToken cancellationToken = default)
    {
        var executor =
            new CaseTaskAgent(repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            TaskCloseCommand, TaskCloseResult>(
                workflow, command, cancellationToken);
    }
}