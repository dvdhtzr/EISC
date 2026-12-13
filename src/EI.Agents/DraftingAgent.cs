using System.Text.Json.Serialization;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

public sealed record DisabledDraftingResult(
    [property: JsonPropertyName("ai_disabled")]
    bool AiDisabled);

/// <summary>
/// M4 drafting policy only. No model provider, transport,
/// document retrieval, or authoritative write is available.
///
/// The worker must persist the required audit and queue
/// disposition records before T08 can be accepted.
/// </summary>
public sealed class DraftingAgent
    : Executor<string, DisabledDraftingResult>
{
    private DraftingAgent() : base("DraftingAgent")
    {
    }

    public override ValueTask<DisabledDraftingResult> HandleAsync(
        string message,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return ValueTask.FromResult(
            new DisabledDraftingResult(true));
    }

    public static Task<DisabledDraftingResult> EvaluateDisabledAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);

        var admission = new DraftingAdmission();
        var drafting = new DraftingAgent();

        Workflow workflow = new WorkflowBuilder(admission)
            .AddEdge(admission, drafting)
            .WithOutputFrom(drafting)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            string,
            DisabledDraftingResult>(
                workflow,
                jobId,
                cancellationToken);
    }

    private sealed class DraftingAdmission()
        : Executor<string, string>("DraftingAdmission")
    {
        public override ValueTask<string> HandleAsync(
            string message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentException.ThrowIfNullOrWhiteSpace(message);

            return ValueTask.FromResult(message);
        }
    }
}