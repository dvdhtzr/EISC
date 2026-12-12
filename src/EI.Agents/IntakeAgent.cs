using EI.Data;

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
}
