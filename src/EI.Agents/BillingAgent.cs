using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

/// <summary>
/// Orchestrates the accepted deterministic billing repository.
/// No financial amount or verification decision is supplied
/// by an agent or model.
/// </summary>
public sealed class BillingAgent
    : Executor<RevenueCommand, RevenueResult>
{
    private readonly ScopedRevenueRepository _repository;
    private readonly RepositoryIdentity _identity;

    private BillingAgent(
        ScopedRevenueRepository repository,
        CallContext context)
        : base("BillingAgent")
    {
        _repository = repository;
        _identity = context.Require(ToolPurpose.Billing);
    }

    public override async ValueTask<RevenueResult> HandleAsync(
        RevenueCommand message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        if (message.Operation is not ("create" or "refresh"))
            throw new InvalidOperationException(
                "Operation is not a billing calculation.");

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

        var executor = new BillingAgent(repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            RevenueCommand, RevenueResult>(
                workflow, command, cancellationToken);
    }
}