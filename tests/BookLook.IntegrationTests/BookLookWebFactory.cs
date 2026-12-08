using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace BookLook.IntegrationTests;

public sealed class BookLookWebFactory : WebApplicationFactory<Program>
{
    private readonly string? _pathBase;
    private readonly string _connectionString;
    private readonly SqliteConnection _keepAliveConnection;

    public BookLookWebFactory(string? pathBase = null)
    {
        _pathBase = pathBase;
        _connectionString = $"Data Source=booklook-test-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAliveConnection = new SqliteConnection(_connectionString);
        _keepAliveConnection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", "");
        builder.UseSetting("ConnectionStrings:Sqlite", _connectionString);
        builder.UseSetting("ConnectionStrings:Redis", "");
        builder.UseSetting("BookLook:UseDemoProviders", "true");
        builder.UseSetting("BookLook:SyncIntervalMinutes", "0");
        builder.UseSetting("BookLook:AlmostDueThresholdDays", "3");
        builder.UseSetting("BookLook:PathBase", _pathBase ?? "");
        builder.UseSetting("BOOKLOOK_ENCRYPTION_KEY", Convert.ToBase64String(Enumerable.Repeat((byte)99, 32).ToArray()));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _keepAliveConnection.Dispose();
        }
    }
}
