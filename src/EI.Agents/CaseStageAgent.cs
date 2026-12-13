using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public abstract class CaseStageAgent
    : Executor<StageReadCommand, StageReadResult>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;
    private readonly string _stage;

    protected CaseStageAgent(
        string name,
        string stage,
        ScopedEventRepository repository,
        CallContext context)
        : base(name)
    {
        _repository = repository;
        _identity = context.Require(
            ToolPurpose.Coordination);

        _stage = stage;
    }

    public override async ValueTask<StageReadResult>
        HandleAsync(
            StageReadCommand message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default) =>
        await _repository.ReadOperationalStageAsync(
            _identity,
            _stage,
            message,
            cancellationToken);

    public static Task<StageReadResult> ExecuteAsync(
        ScopedEventRepository repository,
        CallContext context,
        string stage,
        StageReadCommand command,
        CancellationToken cancellationToken = default)
    {
        CaseStageAgent executor = stage switch
        {
            "intake" =>
                new IntakeAgent(repository, context),

            "evaluation" =>
                new EvaluationChecklistAgent(
                    repository, context),

            "staffing" =>
                new StaffingAgent(repository, context),

            "transition" =>
                new TransitionAgent(repository, context),

            _ => throw new ArgumentException(
                "Unknown operational stage.")
        };

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            StageReadCommand, StageReadResult>(
                workflow,
                command,
                cancellationToken);
    }
}