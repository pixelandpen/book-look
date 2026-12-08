using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BookLook.Application;
using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using BookLook.Application.Services;
using BookLook.Domain.Enums;
using BookLook.Infrastructure;
using BookLook.Infrastructure.Persistence;
using BookLook.Web.Endpoints;
using Microsoft.AspNetCore.Authentication;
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

    if (bool.TryParse(Environment.GetEnvironmentVariable("BOOKLOOK_REQUIRE_EMAIL_VERIFICATION"), out var requireEmail))
    {
        options.RequireEmailVerification = requireEmail;
    }

    if (Environment.GetEnvironmentVariable("BOOKLOOK_PUBLIC_BASE_URL") is { Length: > 0 } envPublicBase)
    {
        options.PublicBaseUrl = envPublicBase;
    }

    if (Environment.GetEnvironmentVariable("BOOKLOOK_EMAIL_FROM") is { Length: > 0 } envEmailFrom)
    {
        options.EmailFrom = envEmailFrom;
    }

    if (Environment.GetEnvironmentVariable("BOOKLOOK_EMAIL_REPLY_TO") is { Length: > 0 } envReplyTo)
    {
        options.EmailReplyTo = envReplyTo;
    }

    if (Environment.GetEnvironmentVariable("RESEND_API_KEY") is { Length: > 0 } envResendKey)
    {
        options.ResendApiKey = envResendKey;
    }

    if (Environment.GetEnvironmentVariable("SMTP_HOST") is { Length: > 0 } envSmtpHost)
    {
        options.SmtpHost = envSmtpHost;
    }

    if (int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var envSmtpPort))
    {
        options.SmtpPort = envSmtpPort;
    }

    if (Environment.GetEnvironmentVariable("SMTP_USERNAME") is { Length: > 0 } envSmtpUser)
    {
        options.SmtpUsername = envSmtpUser;
    }

    if (Environment.GetEnvironmentVariable("SMTP_PASSWORD") is { Length: > 0 } envSmtpPass)
    {
        options.SmtpPassword = envSmtpPass;
    }

    if (bool.TryParse(Environment.GetEnvironmentVariable("SMTP_USE_SSL"), out var envSmtpSsl))
    {
        options.SmtpUseSsl = envSmtpSsl;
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
builder.Services.AddOpenTelemetry()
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

// Reverse proxy support for subdirectory hosting behind Apache/Nginx/Caddy
builder.Services.Configure<ForwardedHeadersOptions>(forwarded =>
{
    forwarded.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
});

// Rate limiting to mitigate brute-force login, registration spam, and MFA guessing
var authRateLimitPerMinute = builder.Environment.IsEnvironment("Testing") ? 1_000 : 25;
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy("auth-strict", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authRateLimitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var secureCookiePolicy = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

// Multi-tenant Cookie Authentication with Security Stamp validation + isolated short-lived MFA challenge cookie
builder.Services.AddAuthentication(AuthSchemes.Session)
    .AddCookie(AuthSchemes.Session, cookie =>
    {
        cookie.Cookie.Name = "booklook.session";
        cookie.Cookie.HttpOnly = true;
        cookie.Cookie.SameSite = SameSiteMode.Lax;
        cookie.Cookie.SecurePolicy = secureCookiePolicy;
        cookie.SlidingExpiration = true;
        cookie.ExpireTimeSpan = TimeSpan.FromDays(14);
        cookie.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        cookie.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        cookie.Events.OnValidatePrincipal = async ctx =>
        {
            if (ctx.Principal is null ||
                !AuthEndpoints.TryReadSessionClaims(ctx.Principal, out var userId, out var securityStamp))
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(AuthSchemes.Session);
                return;
            }

            var authService = ctx.HttpContext.RequestServices.GetRequiredService<AuthService>();
            var valid = await authService.ValidateSessionAsync(userId, securityStamp, ctx.HttpContext.RequestAborted);
            if (valid is null)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(AuthSchemes.Session);
            }
        };
    })
    .AddCookie(AuthSchemes.MfaPending, cookie =>
    {
        cookie.Cookie.Name = "booklook.mfa";
        cookie.Cookie.HttpOnly = true;
        cookie.Cookie.SameSite = SameSiteMode.Strict;
        cookie.Cookie.SecurePolicy = secureCookiePolicy;
        cookie.SlidingExpiration = false;
        cookie.ExpireTimeSpan = TimeSpan.FromMinutes(5);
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

// Security headers (CSP, frame protection, content-type sniffing protection, no-store on personal API responses)
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data: https:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Headers.CacheControl = "no-store";
    }

    await next();
});

// Cross-site request forgery (CSRF) guard for cookie-authenticated API mutations
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        !HttpMethods.IsGet(context.Request.Method) &&
        !HttpMethods.IsHead(context.Request.Method) &&
        !HttpMethods.IsOptions(context.Request.Method))
    {
        var secFetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(secFetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "Cross-site state-changing requests are forbidden." });
            return;
        }

        var origin = context.Request.Headers.Origin.ToString();
        if (!string.IsNullOrWhiteSpace(origin) &&
            Uri.TryCreate(origin, UriKind.Absolute, out var originUri) &&
            !string.Equals(originUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "Cross-origin state-changing requests are forbidden." });
            return;
        }
    }

    await next();
});

app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();

// Populate scoped multi-tenant context from the validated session principal so EF Core Global Query Filters
// and Application services always execute inside the authenticated family's boundary.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var familyRaw = context.User.FindFirstValue(AuthClaimTypes.FamilyId);
        var userRaw = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var email = context.User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        var roleRaw = context.User.FindFirstValue(ClaimTypes.Role);

        if (Guid.TryParse(familyRaw, out var familyId) &&
            Guid.TryParse(userRaw, out var userId) &&
            Enum.TryParse<FamilyRole>(roleRaw, ignoreCase: true, out var role))
        {
            var tenantContext = context.RequestServices.GetRequiredService<TenantContext>();
            tenantContext.SetUser(familyId, userId, email, role);
        }
    }

    await next();
});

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

// Authentication & MFA endpoints
app.MapAuthEndpoints();

// Strictly authenticated multi-tenant API endpoints (every call requires a valid booklook.session cookie)
var apiGroup = app.MapGroup("/api").RequireAuthorization();
apiGroup.MapAccountEndpoints();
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
      "description": "Multi-family library checkout, hold, renewal, and reading tracker for Kitchener & Waterloo Public Libraries.",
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
    const CACHE_NAME = 'booklook-shell-v4';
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
