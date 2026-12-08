using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using BookLook.Application.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Background;

/// <summary>
/// Periodically syncs active library cards across all registered families,
/// running each family inside its own isolated <see cref="TenantContext"/> scope.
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
                List<Guid> familyIds;
                await using (var listScope = scopeFactory.CreateAsyncScope())
                {
                    var db = listScope.ServiceProvider.GetRequiredService<IBookLookDbContext>();
                    familyIds = await db.Families
                        .AsNoTracking()
                        .OrderBy(f => f.Id)
                        .Select(f => f.Id)
                        .ToListAsync(stoppingToken);
                }

                var totalMembers = 0;
                var totalSucceeded = 0;
                var totalFailed = 0;

                foreach (var familyId in familyIds)
                {
                    await using var tenantScope = scopeFactory.CreateAsyncScope();
                    var tenantContext = tenantScope.ServiceProvider.GetRequiredService<TenantContext>();
                    tenantContext.SetFamilyScope(familyId);

                    var syncService = tenantScope.ServiceProvider.GetRequiredService<LibrarySyncService>();
                    var summary = await syncService.SyncAllActiveMembersAsync(stoppingToken);

                    totalMembers += summary.TotalMembers;
                    totalSucceeded += summary.SucceededCount;
                    totalFailed += summary.FailedCount;
                }

                logger.LogInformation(
                    "Scheduled multi-tenant library sync completed across {Families} families: {Succeeded}/{Total} succeeded, {Failed} failed.",
                    familyIds.Count,
                    totalSucceeded,
                    totalMembers,
                    totalFailed);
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
