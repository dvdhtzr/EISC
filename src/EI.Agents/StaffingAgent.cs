using EI.Data;

namespace EI.Agents;

public sealed class StaffingAgent : CaseStageAgent
{
    internal StaffingAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base(
            "StaffingAgent",
            "staffing",
            repository,
            context)
    {
    }
}