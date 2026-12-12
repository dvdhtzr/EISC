using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

/// <summary>
/// Orchestrates existing immutable revenue transitions.
/// Does not transmit claims or initiate real payments.
/// </summary>
public sealed class RevenueAgent
    : Executor<RevenueCommand, RevenueResult>
{
    private readonly ScopedRevenueRepository _repository;
    private readonly RepositoryIdentity _identity;

    private RevenueAgent(
        ScopedRevenueRepository repository,
        CallContext context)
        : base("RevenueAgent")
    {
        _repository = repository;
        _identity = context.Require(ToolPurpose.Billing);
    }

    public override async ValueTask<RevenueResult> HandleAsync(
        RevenueCommand message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        if (message.Operation is not (
            "validate" or "hold" or "release" or
            "submit" or "post_payment" or "reconcile" or
            "correct"))
            throw new InvalidOperationException(
                "Operation is not a revenue transition.");

        return await _repository.ExecuteStableAsync(
            _identity, message, cancellationToken);
    }

    public static Task<RevenueResult> ExecuteAsync(
        ScopedRevenueRepository repository,
        CallContext context,
        RevenueCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        var executor = new RevenueAgent(repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            RevenueCommand, RevenueResult>(
                workflow, command, cancellationToken);
    }
}