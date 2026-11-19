using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInterior.Infrastructure.Notifications;

/// <summary>Runs <see cref="NotificationProcessor"/> every PollSeconds. One worker per process; SKIP LOCKED keeps it safe anyway.</summary>
public sealed class NotificationWorker(
    IServiceScopeFactory scopes,
    IOptions<NotificationOptions> options,
    WorkerStatus status,
    ILogger<NotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WorkerEnabled)
        {
            log.LogWarning("Notification worker is disabled (Notifications:WorkerEnabled=false)");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.PollSeconds)));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationProcessor>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // e.g. database down: keep the service alive and try again next tick.
                status.LastError = ex.GetType().Name;
                log.LogError(ex, "Notification worker run failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
