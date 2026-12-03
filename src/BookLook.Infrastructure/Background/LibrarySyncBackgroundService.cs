using BookLook.Application.Options;
using BookLook.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Background;

/// <summary>
/// Periodically syncs all active household library cards against KPL and WPL.
/// </summary>
public sealed class LibrarySyncBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<BookLookOptions> options,
    ILogger<LibrarySyncBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalMinutes = options.Value.SyncIntervalMinutes;
        if (intervalMinutes <= 0)
        {
            logger.LogInformation("Background library sync is disabled (SyncIntervalMinutes={Minutes}).", intervalMinutes);
            return;
        }

        logger.LogInformation("Background library sync enabled; interval={Minutes} minutes.", intervalMinutes);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var syncService = scope.ServiceProvider.GetRequiredService<LibrarySyncService>();
                var summary = await syncService.SyncAllActiveMembersAsync(stoppingToken);

                logger.LogInformation(
                    "Scheduled library sync completed: {Succeeded}/{Total} succeeded, {Failed} failed.",
                    summary.SucceededCount,
                    summary.TotalMembers,
                    summary.FailedCount);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled library sync encountered an unexpected error.");
            }
        }
    }
}
