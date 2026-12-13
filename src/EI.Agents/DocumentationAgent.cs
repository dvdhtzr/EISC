using EI.Data;
using EI.Domain;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed record DocumentationCommand(
    AppendEventRequest Event,
    string IdempotencyKey,
    string ExpectedPreviousVersion,
    FollowupCommitment? Followup = null);

public sealed record DocumentationResult(
    CaseEvent Event,
    string? DerivedTaskId,
    bool Replayed);

public sealed class DocumentationAgent
    : Executor<DocumentationCommand, DocumentationResult>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;

    private DocumentationAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base("DocumentationAgent")
    {
        _repository = repository;
        _identity = context.Require(ToolPurpose.Coordination);
    }

    public override async ValueTask<DocumentationResult> HandleAsync(
        DocumentationCommand message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        if (message.Followup is { } followup)
        {
            var result =
                await _repository.AppendWithFollowupAsync(
                    _identity,
                    message.Event,
                    followup,
                    message.IdempotencyKey,
                    message.ExpectedPreviousVersion,
                    cancellationToken);

            return new DocumentationResult(
                result.Event,
                result.DerivedTaskId,
                result.Replayed);
        }

        var appended = await _repository.AppendAsync(
            _identity,
            message.Event,
            message.IdempotencyKey,
            message.ExpectedPreviousVersion,
            cancellationToken);

        return new DocumentationResult(
            appended.Event,
            null,
            appended.Replayed);
    }

    public static Task<DocumentationResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        DocumentationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        var executor = new DocumentationAgent(
            repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            DocumentationCommand, DocumentationResult>(
                workflow, command, cancellationToken);
    }
}