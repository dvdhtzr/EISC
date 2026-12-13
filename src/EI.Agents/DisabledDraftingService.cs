using EI.Data;

namespace EI.Agents;

/// <summary>
/// The only drafting admission implementation in M4.
/// No chat client, model client or inference queue exists.
/// </summary>
public sealed class DisabledDraftingService(
    ScopedDraftQueue queue)
{
    public async Task<DisabledDraftingResult> RejectAdmissionAsync(
        CallContext context,
        string caseId,
        string eventId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var identity = context.Require(
            ToolPurpose.Coordination);

        var result = await DraftingAgent.EvaluateDisabledAsync(
            idempotencyKey, cancellationToken);

        if (!result.AiDisabled)
            throw new InvalidOperationException(
                "Drafting policy did not fail closed.");

        await queue.RejectAdmissionAsync(
            identity,
            caseId,
            eventId,
            idempotencyKey,
            cancellationToken);

        return result;
    }

    public Task<bool> DropNextAsync(
        string workerActorId,
        CancellationToken cancellationToken = default) =>
        queue.DropNextAsync(
            workerActorId,
            async (jobId, ct) =>
            {
                var result =
                    await DraftingAgent.EvaluateDisabledAsync(
                        jobId, ct);

                return result.AiDisabled;
            },
            cancellationToken);
}