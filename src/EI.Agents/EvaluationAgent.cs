using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class EvaluationAgent
    : Executor<DocumentWriteCommand, DocumentWriteResult>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;

    private EvaluationAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base("EvaluationAgent")
    {
        _repository = repository;
        _identity = context.Require(
            ToolPurpose.Coordination);
    }

    public override async ValueTask<DocumentWriteResult>
        HandleAsync(
            DocumentWriteCommand message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default) =>
        await _repository.BindDocumentAsync(
            _identity,
            "consent",
            message,
            cancellationToken);

    public static Task<DocumentWriteResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        DocumentWriteCommand command,
        CancellationToken cancellationToken = default)
    {
        var executor = new EvaluationAgent(
            repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            DocumentWriteCommand, DocumentWriteResult>(
                workflow, command, cancellationToken);
    }

    public static Task<StageTaskResult> AssignFollowupAsync(
        ScopedEventRepository repository,
        CallContext context,
        StageTaskCommand command,
        CancellationToken cancellationToken = default) =>
        StageTaskWorkflow.ExecuteAsync(
            repository,
            context,
            "assign_health_followup",
            command,
            cancellationToken);
}
