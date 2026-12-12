using System.Text.Json;
using EI.Agents;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M4FoundationTests
{
    [Fact]
    public async Task Drafting_runs_through_real_MAF_without_a_model()
    {
        var result = await DraftingAgent.EvaluateDisabledAsync(
            "synthetic-m4-job");

        Assert.True(result.AiDisabled);

        using var json = JsonDocument.Parse(
            JsonSerializer.Serialize(result));

        Assert.True(
            json.RootElement.GetProperty("ai_disabled").GetBoolean());

        Assert.Single(
            json.RootElement.EnumerateObject().ToArray());
    }

    [Fact]
    public async Task Independent_workflows_produce_typed_results()
    {
        var tasks = Enumerable.Range(1, 12)
            .Select(i => DraftingAgent.EvaluateDisabledAsync(
                $"synthetic-job-{i}"));

        var results = await Task.WhenAll(tasks);

        Assert.Equal(12, results.Length);
        Assert.All(results, result => Assert.True(result.AiDisabled));
    }

    [Fact]
    public async Task Cancelled_workflow_fails_without_a_result()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
            {
                await DraftingAgent.EvaluateDisabledAsync(
                    "synthetic-cancelled-job",
                    cancellation.Token);
            });
    }

    [Fact]
    public void Empty_job_identity_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            _ = DraftingAgent.EvaluateDisabledAsync(" ");
        });
    }
}