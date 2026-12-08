using System.Text.Json;
using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Caching;

/// <summary>
/// Tenant-isolated, Redis-backed (or in-memory distributed cache fallback) dashboard cache with graceful error resilience.
/// Every cache key is namespaced by <c>familyId</c> so cached dashboards can never cross family boundaries.
/// </summary>
public sealed class RedisDashboardCache(
    IDistributedCache cache,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options,
    ILogger<RedisDashboardCache> logger) : IDashboardCache
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private static string BuildCacheKey(Guid familyId, DateOnly date) =>
        $"dashboard:v2:{familyId:N}:{date:yyyy-MM-dd}";

    public async Task<DashboardResponse?> GetDashboardAsync(
        Guid familyId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
            var json = await cache.GetStringAsync(BuildCacheKey(familyId, today), cancellationToken);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<DashboardResponse>(json, SerializerOptions);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard cache read failed for family {FamilyId}; falling back to database.", familyId);
            return null;
        }
    }

    public async Task SetDashboardAsync(
        Guid familyId,
        DashboardResponse dashboard,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var ttlSeconds = Math.Max(60, options.Value.DashboardCacheSeconds);
            var json = JsonSerializer.Serialize(dashboard, SerializerOptions);
            await cache.SetStringAsync(
                BuildCacheKey(familyId, dashboard.ReferenceDate),
                json,
                new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(ttlSeconds)
                },
                cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard cache write failed for family {FamilyId}; continuing without caching.", familyId);
        }
    }

    public async Task InvalidateAsync(Guid familyId, CancellationToken cancellationToken = default)
    {
        try
        {
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
            await cache.RemoveAsync(BuildCacheKey(familyId, today), cancellationToken);
            await cache.RemoveAsync(BuildCacheKey(familyId, today.AddDays(-1)), cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard cache invalidation failed for family {FamilyId}.", familyId);
        }
    }
}
