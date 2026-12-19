using EI.Data;

namespace EI.Agents;

public sealed class DraftingAvailabilityWorkspace(
    ScopedEventRepository repository)
{
    public Task<DraftingAvailability> ReadAsync(
        CallContext context,string caseId,
        CancellationToken ct = default) =>
        repository.ReadDraftingAvailabilityAsync(
            context.Require(ToolPurpose.Coordination),caseId,ct);
}
