using System.IO.Compression;
using System.Text;
using System.Text.Json.Serialization;
using BookLook.Application;
using BookLook.Application.Options;
using BookLook.Application.Services;
using BookLook.Infrastructure;
using BookLook.Infrastructure.Persistence;
using BookLook.Web.Endpoints;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// Bind BookLook options + allow clean environment variable overrides for Docker / production
builder.Services.Configure<BookLookOptions>(options =>
{
    builder.Configuration.GetSection(BookLookOptions.SectionName).Bind(options);

    if (Environment.GetEnvironmentVariable("BOOKLOOK_PATH_BASE") is { Length: > 0 } envPathBase)
    {
        options.PathBase = envPathBase;
    }

    if (Environment.GetEnvironmentVariable("BOOKLOOK_HOUSEHOLD_PASSPHRASE") is { } envPassphrase &&
        !string.IsNullOrEmpty(envPassphrase))
    {
        options.HouseholdPassphrase = envPassphrase;
    }

    if (bool.TryParse(Environment.GetEnvironmentVariable("BOOKLOOK_USE_DEMO_PROVIDERS"), out var useDemo))
    {
        options.UseDemoProviders = useDemo;
    }

    if (int.TryParse(Environment.GetEnvironmentVariable("BOOKLOOK_ALMOST_DUE_DAYS"), out var almostDueDays))
    {
        options.AlmostDueThresholdDays = almostDueDays;
    }

    if (int.TryParse(Environment.GetEnvironmentVariable("BOOKLOOK_SYNC_INTERVAL_MINUTES"), out var syncMinutes))
    {
        options.SyncIntervalMinutes = syncMinutes;
    }
});

// ASP.NET Core 11 built-in async validation + OpenAPI 3.2 + Zstandard response compression
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.ConfigureHttpJsonOptions(json =>
{
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddResponseCompression(compression =>
{
    compression.EnableForHttps = true;
    compression.Providers.Add<BrotliCompressionProvider>();
    compression.Providers.Add<GzipCompressionProvider>();
    compression.Providers.Add<ZstandardCompressionProvider>();
});

builder.Services.Configure<ZstandardCompressionProviderOptions>(zstd =>
{
    zstd.CompressionOptions = new ZstandardCompressionOptions { Quality = 6 };
});

// Native ASP.NET Core 11 OpenTelemetry tracing (no legacy AspNetCore instrumentation package needed)
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var otel = builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        tracing
            .AddSource("Microsoft.AspNetCore")
            .AddSource(LibrarySyncService.ActivitySource.Name);

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            tracing.AddOtlpExporter();
        }
    });

// Reverse proxy support for https://globalaudience.ca/book-look behind Apache/Nginx/Caddy
// Note: XForwardedPrefix is intentionally omitted because BOOKLOOK_PATH_BASE handles the prefix via UsePathBase
// and proxies that forward /book-look/ in the request path would otherwise double PathBase to /book-look/book-look.
builder.Services.Configure<ForwardedHeadersOptions>(forwarded =>
{
    forwarded.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
});

// Cookie authentication for optional household passphrase protection
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(cookie =>
    {
        cookie.Cookie.Name = "booklook.session";
        cookie.Cookie.HttpOnly = true;
        cookie.Cookie.SameSite = SameSiteMode.Lax;
        cookie.Cookie.SecurePolicy = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        cookie.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddBookLookApplication();
builder.Services.AddBookLookInfrastructure(builder.Configuration);

var app = builder.Build();

// Ensure database schema exists (uses migrations on PostgreSQL when present, or EnsureCreated for SQLite/fresh dev)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BookLookDbContext>();
    if (db.Database.IsNpgsql() && db.Database.GetMigrations().Any())
    {
        await db.Database.MigrateAsync();
    }
    else
    {
        await db.Database.EnsureCreatedAsync();
    }
}

app.UseForwardedHeaders();

var configuredPathBase = app.Services.GetRequiredService<IOptions<BookLookOptions>>().Value.PathBase;
if (!string.IsNullOrWhiteSpace(configuredPathBase))
{
    var normalizedBase = configuredPathBase.StartsWith('/')
        ? configuredPathBase.TrimEnd('/')
        : $"/{configuredPathBase.TrimEnd('/')}";
    app.UsePathBase(normalizedBase);
}

app.UseExceptionHandler();
app.UseResponseCompression();

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.UseHsts();
}

// Security headers (CSP, frame protection, content-type sniffing protection)
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

// ASP.NET Core 11 [ShortCircuit] liveness probe (skips middleware pipeline after routing)
app.MapGet("/health/live", [ShortCircuit] () => Results.Ok(new { status = "healthy" }))
    .AllowAnonymous()
    .WithTags("Health");

app.MapGet("/health/ready", async (BookLookDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    return canConnect
        ? Results.Ok(new { status = "ready", database = db.Database.ProviderName })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
})
.AllowAnonymous()
.WithTags("Health");

// OpenAPI 3.2 document
app.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();

// Auth endpoints
app.MapAuthEndpoints();

// Protected API endpoints (enforces household passphrase cookie whenever configured)
var apiGroup = app.MapGroup("/api");
apiGroup.AddEndpointFilter(async (context, next) =>
{
    var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<BookLookOptions>>().Value;
    if (!string.IsNullOrWhiteSpace(options.HouseholdPassphrase) &&
        !(context.HttpContext.User.Identity?.IsAuthenticated ?? false))
    {
        return Results.Problem(
            title: "Authentication required",
            detail: "Please sign in with your household passphrase.",
            statusCode: StatusCodes.Status401Unauthorized);
    }

    return await next(context);
});

apiGroup.MapMemberEndpoints();
apiGroup.MapLibraryDataEndpoints();

// Dynamic PathBase-aware PWA shell, manifest, and service worker (supports both / and /book-look)
app.MapGet("/manifest.webmanifest", (HttpContext httpContext) =>
{
    var basePath = (httpContext.Request.PathBase.Value ?? string.Empty).TrimEnd('/');
    var startUrl = string.IsNullOrEmpty(basePath) ? "/" : $"{basePath}/";

    var manifest = $$"""
    {
      "name": "Book Look — Family Library Tracker",
      "short_name": "Book Look",
      "description": "Track checkouts, due dates, holds, renewals, and ratings for Kitchener & Waterloo Public Libraries.",
      "start_url": "{{startUrl}}",
      "scope": "{{startUrl}}",
      "display": "standalone",
      "orientation": "portrait",
      "background_color": "#FAF8F4",
      "theme_color": "#1B4D3E",
      "icons": [
        {
          "src": "{{basePath}}/icons/icon-192.png",
          "sizes": "192x192",
          "type": "image/png",
          "purpose": "any maskable"
        },
        {
          "src": "{{basePath}}/icons/icon-512.png",
          "sizes": "512x512",
          "type": "image/png",
          "purpose": "any maskable"
        },
        {
          "src": "{{basePath}}/icons/icon.svg",
          "sizes": "any",
          "type": "image/svg+xml"
        }
      ]
    }
    """;

    return Results.Text(manifest, "application/manifest+json", Encoding.UTF8);
}).AllowAnonymous();

app.MapGet("/sw.js", (HttpContext httpContext) =>
{
    var basePath = (httpContext.Request.PathBase.Value ?? string.Empty).TrimEnd('/');
    var shellUrl = string.IsNullOrEmpty(basePath) ? "/" : $"{basePath}/";

    var sw = $$"""
    const CACHE_NAME = 'booklook-shell-v1';
    const BASE_PATH = '{{basePath}}';
    const SHELL_ASSETS = [
      '{{shellUrl}}',
      `${BASE_PATH}/styles.css`,
      `${BASE_PATH}/app.js`,
      `${BASE_PATH}/manifest.webmanifest`,
      `${BASE_PATH}/icons/icon.svg`
    ];

    self.addEventListener('install', (event) => {
      event.waitUntil(
        caches.open(CACHE_NAME).then((cache) => cache.addAll(SHELL_ASSETS)).then(() => self.skipWaiting())
      );
    });

    self.addEventListener('activate', (event) => {
      event.waitUntil(
        caches.keys().then((keys) =>
          Promise.all(keys.filter((k) => k !== CACHE_NAME).map((k) => caches.delete(k)))
        ).then(() => self.clients.claim())
      );
    });

    self.addEventListener('fetch', (event) => {
      const url = new URL(event.request.url);
      if (event.request.method !== 'GET' || url.pathname.includes('/api/')) {
        return;
      }

      event.respondWith(
        fetch(event.request)
          .then((response) => {
            if (response.ok && url.origin === self.location.origin) {
              const copy = response.clone();
              caches.open(CACHE_NAME).then((cache) => cache.put(event.request, copy));
            }
            return response;
          })
          .catch(() => caches.match(event.request).then((cached) => cached || caches.match('{{shellUrl}}')))
      );
    });
    """;

    httpContext.Response.Headers.CacheControl = "no-cache";
    return Results.Text(sw, "application/javascript", Encoding.UTF8);
}).AllowAnonymous();

app.MapGet("/", async (HttpContext httpContext, IWebHostEnvironment env) =>
{
    var indexPath = Path.Combine(env.WebRootPath, "index.html");
    var html = await File.ReadAllTextAsync(indexPath);
    var basePath = (httpContext.Request.PathBase.Value ?? string.Empty).TrimEnd('/');
    var rendered = html.Replace("{{BASE_PATH}}", basePath, StringComparison.Ordinal);
    httpContext.Response.Headers.CacheControl = "no-cache";
    return Results.Text(rendered, "text/html", Encoding.UTF8);
}).AllowAnonymous();

await app.RunAsync();

// Expose Program for WebApplicationFactory<Program> integration tests
public partial class Program;
