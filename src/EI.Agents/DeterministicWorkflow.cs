using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

/// <summary>
/// Executes an actual Microsoft Agent Framework workflow.
/// Business transactions remain the responsibility of the
/// deterministic tools and scoped repositories.
/// </summary>
internal static class DeterministicWorkflow
{
    public static async Task<TOutput> ExecuteAsync<TInput, TOutput>(
        Workflow workflow,
        TInput input,
        CancellationToken cancellationToken = default)
        where TInput : notnull
        where TOutput : notnull
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using Run run = await InProcessExecution.RunAsync(
            workflow,
            input,
            cancellationToken: cancellationToken);

        var outputs = run.NewEvents
            .OfType<WorkflowOutputEvent>()
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();

        if (outputs.Length != 1 ||
            outputs[0].Data is not TOutput result)
        {
            throw new InvalidOperationException(
                "Workflow did not produce exactly one typed result.");
        }

        return result;
    }
}