using EI.Data;

namespace EI.Agents;

public sealed class TransitionAgent : CaseStageAgent
{
    internal TransitionAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base(
            "TransitionAgent",
            "transition",
            repository,
            context)
    {
    }

    public static Task<ReviewTransitionResult> ExecuteActionAsync(
        ScopedEventRepository repository,
        CallContext context,
        ReviewTransitionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Operation != "plan_transition")
            throw new ArgumentException(
                "Operation does not belong to this agent.");

        return ReviewTransitionWorkflow.ExecuteAsync(
            repository, context, "TransitionAgent",
            command, cancellationToken);
    }

    public static Task<CompletionResult> CompleteAsync(
        ScopedEventRepository repository,
        CallContext context,
        CompletionCommand command,
        CancellationToken ct = default)
    {
        if (command.Operation is not ("record_cpse_notification" or "record_packet_transfer" or "close_ei"))
            throw new ArgumentException(
                "Operation does not belong to this agent.");

        var identity = context.Require(
            ToolPurpose.Coordination);

        return AuthorizationReviewWorkflow.ExecuteAsync<
            CompletionCommand, CompletionResult>(
                "TransitionAgentCompletion",
                command,
                (input, token) =>
                    repository.CompleteCaseActionAsync(
                        identity, input, token),
                ct);
    }
    public static Task<ClosureHistoryResult>
        ReadClosureAsync(
            ScopedEventRepository repository,
            CallContext context,
            ClosureHistoryCommand command,
            CancellationToken ct = default)
    {
        var identity = context.Require(
            ToolPurpose.Coordination);

        return AuthorizationReviewWorkflow.ExecuteAsync<
            ClosureHistoryCommand, ClosureHistoryResult>(
                "ReadClosureHistory",
                command,
                (input, token) =>
                    repository.ReadClosureHistoryAsync(
                        identity, input, token),
                ct);
    }

    public static Task<TransitionReadinessResult> ReadReadinessAsync(
        ScopedEventRepository repository,
        CallContext context,
        string caseId,
        string transitionId,
        CancellationToken ct = default)
    {
        var identity = context.Require(ToolPurpose.Coordination);
        return AuthorizationReviewWorkflow.ExecuteAsync<
            (string CaseId, string TransitionId), TransitionReadinessResult>(
                "ReadTransitionReadiness",
                (caseId, transitionId),
                (input, token) => repository.ReadTransitionReadinessAsync(
                    identity, input.CaseId, input.TransitionId, token), ct);
    }
}
