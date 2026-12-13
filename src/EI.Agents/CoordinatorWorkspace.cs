using EI.Data;

namespace EI.Agents;

public sealed class CoordinatorWorkspace(
    ScopedEventRepository repository)
{
    public Task<CoordinatorQueueSnapshot> ReadQueueAsync(
        CallContext context,
        CancellationToken ct = default) =>
        repository.ReadWorkQueueAsync(
            context.Require(ToolPurpose.Coordination),
            ct);
}
