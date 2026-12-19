using EI.Data;

namespace EI.Api;

internal sealed class EmergencyExpiryWorker(
    ScopedEventRepository repository,
    ILogger<EmergencyExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(
            TimeSpan.FromSeconds(15));

        try
        {
            do
            {
                try
                {
                    await repository.SweepEmergencyGrantsAsync(
                        stoppingToken);
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    // No grant, patient or credential details
                    // are emitted to diagnostic logs.
                    logger.LogWarning(
                        "Emergency expiry audit sweep unavailable; " +
                        "expired access remains denied.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Normal application shutdown.
        }
    }
}
