using EI.Agents;
using Microsoft.Extensions.Hosting;

namespace EI.Worker;

public sealed class DeterministicJobWorker(
    DeterministicDispatchService dispatcher,
    string workerActorId)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var processed = await dispatcher.ProcessNextAsync(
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