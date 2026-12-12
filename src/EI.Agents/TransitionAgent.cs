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
}
