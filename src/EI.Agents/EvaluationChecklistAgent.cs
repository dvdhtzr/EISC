using EI.Data;

namespace EI.Agents;

public sealed class EvaluationChecklistAgent : CaseStageAgent
{
    internal EvaluationChecklistAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base(
            "EvaluationChecklistAgent",
            "evaluation",
            repository,
            context)
    {
    }
}