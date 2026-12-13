using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class ReviewAgent
    : Executor<DocumentWriteCommand, DocumentWriteResult>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;

    private ReviewAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base("ReviewAgent")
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
            "plan",
            message,
            cancellationToken);

    public static Task<DocumentWriteResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        DocumentWriteCommand command,
        CancellationToken cancellationToken = default)
    {
        var executor = new ReviewAgent(
            repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            DocumentWriteCommand, DocumentWriteResult>(
                workflow, command, cancellationToken);
    }

    public static Task<ReviewTransitionResult> ExecuteActionAsync(
        ScopedEventRepository repository,
        CallContext context,
        ReviewTransitionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Operation is not ("record_change_request" or "route_to_eiod"))
            throw new ArgumentException(
                "Operation does not belong to this agent.");

        return ReviewTransitionWorkflow.ExecuteAsync(
            repository, context, "ReviewAgent",
            command, cancellationToken);
    }

    public static Task<AuthorizationApprovalResult>
        RegisterApprovalAsync(
            ScopedEventRepository repository,
            CallContext context,
            AuthorizationApprovalCommand command,
            CancellationToken ct = default)
    {
        var identity = context.Require(
            ToolPurpose.Coordination);

        return AuthorizationReviewWorkflow.ExecuteAsync<
            AuthorizationApprovalCommand,
            AuthorizationApprovalResult>(
                "RegisterAuthorizationApproval",
                command,
                (input, token) =>
                    repository.RegisterAuthorizationApprovalAsync(
                        identity, input, token),
                ct);
    }

    public static Task<AuthorizationHistoryResult>
        ReadAuthorizationAsync(
            ScopedEventRepository repository,
            CallContext context,
            AuthorizationHistoryCommand command,
            CancellationToken ct = default)
    {
        var identity = context.Require(
            ToolPurpose.Coordination);

        return AuthorizationReviewWorkflow.ExecuteAsync<
            AuthorizationHistoryCommand,
            AuthorizationHistoryResult>(
                "ReadAuthorizationHistory",
                command,
                (input, token) =>
                    repository.ReadAuthorizationHistoryAsync(
                        identity, input, token),
                ct);
    }

    public static Task<CompletionResult> CompleteAsync(
        ScopedEventRepository repository,
        CallContext context,
        CompletionCommand command,
        CancellationToken ct = default)
    {
        if (command.Operation != "link_prior_visit")
            throw new ArgumentException(
                "Operation does not belong to this agent.");

        var identity = context.Require(
            ToolPurpose.Coordination);

        return AuthorizationReviewWorkflow.ExecuteAsync<
            CompletionCommand, CompletionResult>(
                "ReviewAgentCompletion",
                command,
                (input, token) =>
                    repository.CompleteCaseActionAsync(
                        identity, input, token),
                ct);
    }
}
