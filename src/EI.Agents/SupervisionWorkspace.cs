using EI.Data;

namespace EI.Agents;

public sealed class SupervisionWorkspace(ScopedEventRepository repository)
{
    public Task<SupervisionSnapshot> ReadAsync(CallContext context,CancellationToken ct=default) =>
        repository.ReadSupervisionQueueAsync(context.Require(ToolPurpose.Audit),ct);
}
