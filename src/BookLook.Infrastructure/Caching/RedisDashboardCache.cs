using System.Text.Json;
using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Caching;

/// <summary>
/// Redis-backed (or in-memory distributed cache fallback) dashboard cache with graceful error resilience.
/// </summary>
public sealed class RedisDashboardCache(
    IDistributedCache cache,
    IOptions<BookLookOptions> options,
    ILogger<RedisDashboardCache> logger) : IDashboardCache
{
    private const string CacheKey = "booklook:dashboard:v1";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task<DashboardResponse?> GetDashboardAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var json = await cache.GetStringAsync(CacheKey, cancellationToken);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<DashboardResponse>(json, SerializerOptions);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard cache read failed; falling back to PostgreSQL.");
            return null;
        }
    }

    public async Task SetDashboardAsync(DashboardResponse dashboard, CancellationToken cancellationToken = default)
    {
        try
        {
            var ttlSeconds = Math.Max(5, options.Value.DashboardCacheSeconds);
            var json = JsonSerializer.Serialize(dashboard, SerializerOptions);
            await cache.SetStringAsync(
                CacheKey,
                json,
                new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(ttlSeconds)
                },
                cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard cache write failed; continuing without caching.");
        }
    }

    public async Task InvalidateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await cache.RemoveAsync(CacheKey, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard cache invalidation failed.");
        }
    }
}
