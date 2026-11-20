using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInterior.Infrastructure.Events;

/// <summary>Loads the SKU list, then flushes interest counters to event_daily every FlushSeconds and once more on shutdown.</summary>
public sealed class EventFlushWorker(EventCounter counter, IOptions<EventOptions> options, ILogger<EventFlushWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.FlushSeconds)));
        do
        {
            try
            {
                await counter.RefreshCatalogAsync(force: false, stoppingToken);
                await counter.FlushAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Event flush loop failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try
        {
            await counter.FlushAsync(cancellationToken); // don't lose the last minute of counts on restart
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Final event flush failed");
        }
    }
}
