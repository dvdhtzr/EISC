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
}