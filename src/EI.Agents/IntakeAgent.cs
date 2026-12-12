using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed class IntakeAgent : CaseStageAgent
{
    internal IntakeAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base(
            "IntakeAgent",
            "intake",
            repository,
            context)
    {
    }

    public static Task<StageTaskResult> StartReferralClockAsync(
        ScopedEventRepository repository,
        CallContext context,
        StageTaskCommand command,
        CancellationToken cancellationToken = default) =>
        StageTaskWorkflow.ExecuteAsync(
            repository,
            context,
            "start_referral_clock",
            command,
            cancellationToken);

    private sealed class AdmissionExecutor
        : Executor<
            ReferralAdmissionCommand,
            ReferralAdmissionResult>
    {
        private readonly ScopedEventRepository _repository;
        private readonly RepositoryIdentity _identity;

        internal AdmissionExecutor(
            ScopedEventRepository repository,
            CallContext context)
            : base("IntakeAdmission")
        {
            _repository = repository;
            _identity = context.Require(
                ToolPurpose.Coordination);
        }

        public override async ValueTask<
            ReferralAdmissionResult> HandleAsync(
                ReferralAdmissionCommand message,
                IWorkflowContext context,
                CancellationToken cancellationToken = default) =>
            await _repository.AdmitReferralAsync(
                _identity, message, cancellationToken);
    }

    public static Task<ReferralAdmissionResult>
        AdmitReferralAsync(
            ScopedEventRepository repository,
            CallContext context,
            ReferralAdmissionCommand command,
            CancellationToken cancellationToken = default)
    {
        var executor = new AdmissionExecutor(
            repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            ReferralAdmissionCommand, ReferralAdmissionResult>(
                workflow, command, cancellationToken);
    }
}
