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
}