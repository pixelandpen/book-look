using BookLook.Domain.Entities;
using BookLook.Domain.Enums;
using BookLook.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace BookLook.IntegrationTests;

/// <summary>
/// Real PostgreSQL 17 integration test via Testcontainers.
/// Runs when <c>BOOKLOOK_RUN_POSTGRES_TESTS=true</c> (e.g. in CI or whenever Docker is running).
/// </summary>
public sealed class PostgresIntegrationTests
{
    [Fact]
    public async Task NpgsqlSchemaAndComplexFeedbackType_PersistAndQueryInRealPostgres()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("BOOKLOOK_RUN_POSTGRES_TESTS"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("booklook_test")
            .WithUsername("booklook")
            .WithPassword("booklook_test")
            .Build();

        await postgres.StartAsync();

        var options = new DbContextOptionsBuilder<BookLookDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .Options;

        await using var db = new BookLookDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = DateTimeOffset.UtcNow;
        var family = new Family
        {
            Name = "Postgres Test Family",
            AlmostDueThresholdDays = 3,
            CreatedAt = now
        };
        db.Families.Add(family);

        var member = new HouseholdMember
        {
            Family = family,
            DisplayName = "Postgres Test Member",
            LibrarySystem = LibrarySystem.Kpl,
            EncryptedFullName = "v2:test:tag:name",
            EncryptedCardNumber = "v2:test:tag:card",
            EncryptedPassword = "v2:test:tag:pass",
            CardNumberHash = "hash-pg-1",
            MaskedCardNumber = "••••1234",
            CreatedAt = now
        };

        var item = new CatalogItem
        {
            LibrarySystem = LibrarySystem.Kpl,
            ExternalCatalogId = "pg-bib-1",
            Title = "PostgreSQL Deep Dive",
            MediaType = MediaType.Book,
            FirstSeenAt = now,
            LastSeenAt = now
        };

        var checkout = new CheckoutRecord
        {
            Family = family,
            HouseholdMember = member,
            CatalogItem = item,
            ExternalCheckoutId = "pg-chk-1",
            FirstCheckedOutOn = new DateOnly(2026, 11, 1),
            DueDate = new DateOnly(2026, 11, 22),
            ReturnedOn = new DateOnly(2026, 11, 18),
            LastSyncedAt = now
        };
        checkout.UpdateFeedback(wasReadOrUsed: true, rating: 5, notes: "Great reference", now);

        db.CheckoutRecords.Add(checkout);
        await db.SaveChangesAsync();

        var loaded = await db.CheckoutRecords
            .AsNoTracking()
            .Include(r => r.CatalogItem)
            .SingleAsync(r => r.ExternalCheckoutId == "pg-chk-1");

        Assert.Equal("PostgreSQL Deep Dive", loaded.CatalogItem.Title);
        Assert.True(loaded.Feedback.WasReadOrUsed);
        Assert.Equal(5, loaded.Feedback.Rating);
        Assert.Equal(new DateOnly(2026, 11, 1), loaded.FirstCheckedOutOn);
        Assert.Equal(new DateOnly(2026, 11, 18), loaded.ReturnedOn);
    }
}
