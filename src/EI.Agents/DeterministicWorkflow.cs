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

        var events = run.NewEvents.ToArray();

        var error = events
            .OfType<WorkflowErrorEvent>()
            .FirstOrDefault();

        if (error is not null)
        {
            if (error.Exception is { } exception)
            {
                // MAF invokes executor handlers through
                // reflection. Preserve the underlying domain
                // or repository exception and its stack trace.
                // Do not treat invocation wrappers as new
                // application-level failure categories.
                while (exception is
                    System.Reflection.TargetInvocationException
                    {
                        InnerException: { } inner
                    })
                {
                    exception = inner;
                }

                System.Runtime.ExceptionServices
                    .ExceptionDispatchInfo
                    .Capture(exception)
                    .Throw();
            }

            throw new InvalidOperationException(
                "Workflow execution failed.");
        }

        var outputs = events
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