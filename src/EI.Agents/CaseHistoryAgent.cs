using EI.Data;
using EI.Domain;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class CaseHistoryAgent
    : Executor<DateTimeOffset, CaseEvent[]>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;
    private readonly string _caseId;

    private CaseHistoryAgent(
        ScopedEventRepository repository,
        CallContext context,
        string caseId)
        : base("CaseHistoryAgent")
    {
        _repository = repository;
        _identity = context.Require(
            ToolPurpose.Coordination);

        _caseId = caseId;
    }

    public override async ValueTask<CaseEvent[]> HandleAsync(
        DateTimeOffset message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        var events = await _repository.ReadAsOfAsync(
            _identity,
            _caseId,
            message,
            cancellationToken);

        return events.ToArray();
    }

    public static Task<CaseEvent[]> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        string caseId,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default)
    {
        var executor = new CaseHistoryAgent(
            repository, context, caseId);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            DateTimeOffset, CaseEvent[]>(
                workflow, asOf, cancellationToken);
    }
}