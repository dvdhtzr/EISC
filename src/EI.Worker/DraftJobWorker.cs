using EI.Agents;
using Microsoft.Extensions.Hosting;

namespace EI.Worker;

public sealed class DraftJobWorker(
    DisabledDraftingService drafting,
    string workerActorId)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var processed = await drafting.DropNextAsync(
                workerActorId,
                stoppingToken);

            if (!processed)
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(1),
                    stoppingToken);
            }
        }
    }
}