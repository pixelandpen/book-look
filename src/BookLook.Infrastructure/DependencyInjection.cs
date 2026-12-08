using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using BookLook.Domain.Enums;
using BookLook.Infrastructure.Background;
using BookLook.Infrastructure.Caching;
using BookLook.Infrastructure.Email;
using BookLook.Infrastructure.Libraries;
using BookLook.Infrastructure.Persistence;
using BookLook.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddBookLookInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);

        // Scoped multi-tenant context shared by middleware, services, and EF Core Global Query Filters
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());

        var postgresConn = configuration.GetConnectionString("Postgres");
        var sqliteConn = configuration.GetConnectionString("Sqlite");

        services.AddDbContext<BookLookDbContext>(options =>
        {
            if (!string.IsNullOrWhiteSpace(postgresConn))
            {
                options.UseNpgsql(postgresConn, npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(BookLookDbContext).Assembly.GetName().Name);
                    npgsql.EnableRetryOnFailure(maxRetryCount: 5);
                    npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                });
            }
            else if (!string.IsNullOrWhiteSpace(sqliteConn))
            {
                options.UseSqlite(sqliteConn, sqlite =>
                    sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
            }
            else
            {
                throw new InvalidOperationException(
                    "No database connection string is configured. Set ConnectionStrings:Postgres (or ConnectionStrings:Sqlite for local development).");
            }
        });

        services.AddScoped<IBookLookDbContext>(sp => sp.GetRequiredService<BookLookDbContext>());

        var redisConn = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConn))
        {
            services.AddStackExchangeRedisCache(redis =>
            {
                redis.Configuration = redisConn;
                redis.InstanceName = "booklook:";
            });
        }
        else
        {
            services.AddDistributedMemoryCache();
        }

        services.AddSingleton<ICredentialProtector, AesGcmCredentialProtector>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ITotpService, TotpService>();
        services.AddHttpClient<ResendEmailSender>();
        services.AddSingleton<SmtpEmailSender>();
        services.AddSingleton<DevConsoleEmailSender>();
        services.AddTransient<IEmailSender>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<BookLookOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(opts.ResendApiKey))
            {
                return sp.GetRequiredService<ResendEmailSender>();
            }

            if (!string.IsNullOrWhiteSpace(opts.SmtpHost))
            {
                return sp.GetRequiredService<SmtpEmailSender>();
            }

            return sp.GetRequiredService<DevConsoleEmailSender>();
        });
        services.AddSingleton<IDashboardCache, RedisDashboardCache>();

        services.AddSingleton<ILibraryCatalogClientFactory>(sp =>
        {
            var timeProvider = sp.GetRequiredService<TimeProvider>();
            var options = sp.GetRequiredService<IOptions<BookLookOptions>>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<VegaCasCatalogClient>>();

            var liveKpl = new VegaCasCatalogClient(LibrarySystem.Kpl, options, timeProvider, logger);
            var liveWpl = new VegaCasCatalogClient(LibrarySystem.Wpl, options, timeProvider, logger);
            var demoKpl = new DemoLibraryCatalogClient(LibrarySystem.Kpl, timeProvider);
            var demoWpl = new DemoLibraryCatalogClient(LibrarySystem.Wpl, timeProvider);
            return new LibraryCatalogClientFactory(liveKpl, liveWpl, demoKpl, demoWpl, options);
        });

        services.AddHostedService<LibrarySyncBackgroundService>();

        return services;
    }
}
