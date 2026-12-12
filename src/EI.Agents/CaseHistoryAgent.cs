using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class CaseHistoryAgent
    : Executor<DateTimeOffset, CaseHistoryResult>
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

    public override async ValueTask<CaseHistoryResult> HandleAsync(
        DateTimeOffset message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default) =>
        await _repository.ReadCaseHistoryAsync(
            _identity,
            _caseId,
            message,
            cancellationToken);

    public static Task<CaseHistoryResult> ExecuteAsync(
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
            DateTimeOffset, CaseHistoryResult>(
                workflow, asOf, cancellationToken);
    }
}