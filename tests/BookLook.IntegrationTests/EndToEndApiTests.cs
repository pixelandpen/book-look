using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using BookLook.Application.Contracts;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;
using BookLook.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BookLook.IntegrationTests;

public sealed class EndToEndApiTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task HealthAndOpenApi32Endpoints_ReturnSuccess()
    {
        await using var factory = new BookLookWebFactory();
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var openApi = await client.GetStringAsync("/openapi/v1.json");
        Assert.Contains("\"openapi\": \"3.2", openApi, StringComparison.Ordinal);
        Assert.Contains("/api/dashboard", openApi, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullFamilyLifecycle_EncryptsCredentials_SyncsKplAndWpl_RenewsAndRatesItems()
    {
        await using var factory = new BookLookWebFactory();
        using var client = factory.CreateClient();

        // 1. Add KPL and WPL family cards (including First and Last Name required by III CAS login)
        const string kplFullNamePlain = "Jordan Sample";
        const string kplCardPlain = "29123 0004 45566";
        const string kplPinPlain = "secret-pin-4455";

        var createKpl = await client.PostAsJsonAsync("/api/members", new
        {
            displayName = "Jordan",
            fullName = kplFullNamePlain,
            librarySystem = "Kpl",
            cardNumber = kplCardPlain,
            password = kplPinPlain,
            autoRenewAlmostDue = false
        });
        Assert.Equal(HttpStatusCode.Created, createKpl.StatusCode);
        var kplMember = await createKpl.Content.ReadFromJsonAsync<MemberCreated>(JsonOptions);
        Assert.NotNull(kplMember);
        Assert.Equal("••••5566", kplMember.MaskedCardNumber);

        // 2. Verify full name, card number, and PIN are all encrypted at rest in database (never plaintext)
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BookLookDbContext>();
            var stored = await db.HouseholdMembers.AsNoTracking().SingleAsync(m => m.Id == kplMember.MemberId);
            Assert.DoesNotContain(kplFullNamePlain, stored.EncryptedFullName, StringComparison.Ordinal);
            Assert.DoesNotContain("29123000445566", stored.EncryptedCardNumber, StringComparison.Ordinal);
            Assert.DoesNotContain(kplPinPlain, stored.EncryptedPassword, StringComparison.Ordinal);
            Assert.StartsWith("v1:", stored.EncryptedFullName, StringComparison.Ordinal);
            Assert.StartsWith("v1:", stored.EncryptedCardNumber, StringComparison.Ordinal);
            Assert.StartsWith("v1:", stored.EncryptedPassword, StringComparison.Ordinal);
        }

        // 3. Duplicate library card rejected via ASP.NET Core 11 async validation (even with spaces removed)
        var duplicateKpl = await client.PostAsJsonAsync("/api/members", new
        {
            displayName = "Jordan Duplicate",
            fullName = kplFullNamePlain,
            librarySystem = "Kpl",
            cardNumber = "29123000445566",
            password = "another-pin"
        });
        Assert.Equal(HttpStatusCode.BadRequest, duplicateKpl.StatusCode);

        // 4. Add WPL card
        var createWpl = await client.PostAsJsonAsync("/api/members", new
        {
            displayName = "Casey",
            fullName = "Casey Sample",
            librarySystem = "Wpl",
            cardNumber = "29456000778899",
            password = "wpl-pin-7788",
            autoRenewAlmostDue = false
        });
        Assert.Equal(HttpStatusCode.Created, createWpl.StatusCode);

        // 5. Sync all cards
        var syncResp = await client.PostAsync("/api/members/sync-all", null);
        Assert.Equal(HttpStatusCode.OK, syncResp.StatusCode);
        var syncAll = await syncResp.Content.ReadFromJsonAsync<SyncAllResponse>(JsonOptions);
        Assert.NotNull(syncAll);
        Assert.Equal(2, syncAll.TotalMembers);
        Assert.Equal(2, syncAll.SucceededCount);

        // 6. Verify Dashboard shows KPL + WPL checkouts, holds ready for pickup, account portal URLs, and X-Cache MISS -> HIT
        var dashResp1 = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashResp1.StatusCode);
        Assert.Equal("MISS", dashResp1.Headers.GetValues("X-Cache").Single());
        var dashboard = await dashResp1.Content.ReadFromJsonAsync<DashboardResponse>(JsonOptions);
        Assert.NotNull(dashboard);

        var dashResp2 = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashResp2.StatusCode);
        Assert.Equal("HIT", dashResp2.Headers.GetValues("X-Cache").Single());
        Assert.Equal(7, dashboard.Stats.ActiveCheckouts); // 4 KPL + 3 WPL demo items
        Assert.Equal(1, dashboard.Stats.OverdueCount);
        Assert.Equal(4, dashboard.Stats.AlmostDueCount);
        Assert.Equal(2, dashboard.Stats.BlockedByHoldCount);
        Assert.Equal(2, dashboard.Stats.RenewableAlmostDueCount);
        Assert.Equal(3, dashboard.Stats.ActiveHoldsCount);
        Assert.Equal(1, dashboard.Stats.HoldsReadyForPickupCount);
        Assert.Single(dashboard.ReadyForPickupHolds);

        // C# 15 extension indexer on DashboardResponse
        Assert.Equal("https://kpl-kitch.ca.iiivega.com/portal", dashboard["Jordan"]?.PortalUrl);
        Assert.Equal("https://wpl-kitch.ca.iiivega.com/portal", dashboard["Casey"]?.PortalUrl);

        // Verify /api/holds?readyOnly=true returns holds ready for pickup
        var readyHolds = await client.GetFromJsonAsync<List<HoldItemDto>>("/api/holds?readyOnly=true", JsonOptions);
        Assert.NotNull(readyHolds);
        var readyHold = Assert.Single(readyHolds);
        Assert.True(readyHold.IsReadyForPickup);

        // 7. Renew eligible almost-due item -> 200 OK with extended due date
        var eligible = dashboard.AlmostDueItems.First(i => i.CanRenewNow);
        var renewOkResp = await client.PostAsync($"/api/checkouts/{eligible.Id}/renew", null);
        Assert.Equal(HttpStatusCode.OK, renewOkResp.StatusCode);
        var renewed = await renewOkResp.Content.ReadFromJsonAsync<RenewalSucceeded>(JsonOptions);
        Assert.NotNull(renewed);
        Assert.Equal(eligible.DueDate.AddDays(21), renewed.NewDueDate);

        // 8. Attempt to renew hold-blocked item -> 409 Conflict with blocked_by_hold
        var holdItem = dashboard.AlmostDueItems.First(i => i.HasHoldsByOthers);
        var holdResp = await client.PostAsync($"/api/checkouts/{holdItem.Id}/renew", null);
        Assert.Equal(HttpStatusCode.Conflict, holdResp.StatusCode);
        var holdBody = await holdResp.Content.ReadAsStringAsync();
        Assert.Contains("blocked_by_hold", holdBody, StringComparison.Ordinal);

        // 9. Attempt to renew past-due item -> 409 Conflict with past_due
        var pastDueItem = dashboard.OverdueItems[0];
        var pastDueResp = await client.PostAsync($"/api/checkouts/{pastDueItem.Id}/renew", null);
        Assert.Equal(HttpStatusCode.Conflict, pastDueResp.StatusCode);
        var pastDueBody = await pastDueResp.Content.ReadAsStringAsync();
        Assert.Contains("past_due", pastDueBody, StringComparison.Ordinal);

        // 9b. Batch renew remaining almost-due items -> renews remaining eligible WPL item and skips hold-blocked items
        var batchResp = await client.PostAsync("/api/checkouts/renew-almost-due", null);
        Assert.Equal(HttpStatusCode.OK, batchResp.StatusCode);
        var batch = await batchResp.Content.ReadFromJsonAsync<BatchRenewalResponse>(JsonOptions);
        Assert.NotNull(batch);
        Assert.Equal(1, batch.RenewedCount);
        Assert.Equal(2, batch.BlockedOrSkippedCount);

        // 10. Save reading/usage feedback: Read = true + 5 stars
        var feedbackOk = await client.PutAsJsonAsync($"/api/checkouts/{eligible.Id}/feedback", new
        {
            wasReadOrUsed = true,
            rating = 5,
            notes = "Whole family loved this!"
        });
        Assert.Equal(HttpStatusCode.OK, feedbackOk.StatusCode);

        // 11. Save reading/usage feedback: Read = false + rating = 3 -> rejected (400 BadRequest)
        var feedbackInvalid = await client.PutAsJsonAsync($"/api/checkouts/{holdItem.Id}/feedback", new
        {
            wasReadOrUsed = false,
            rating = 3
        });
        Assert.Equal(HttpStatusCode.BadRequest, feedbackInvalid.StatusCode);

        // 12. Save reading/usage feedback: Read = false + rating = null (N/A) -> 200 OK
        var feedbackNa = await client.PutAsJsonAsync($"/api/checkouts/{holdItem.Id}/feedback", new
        {
            wasReadOrUsed = false,
            rating = (int?)null,
            notes = "Returned before finishing"
        });
        Assert.Equal(HttpStatusCode.OK, feedbackNa.StatusCode);

        // 13. Verify Catalog endpoint contains all persisted KPL & WPL entries (checkouts + holds)
        var catalog = await client.GetFromJsonAsync<List<CatalogItemSummaryDto>>("/api/catalog", JsonOptions);
        Assert.NotNull(catalog);
        Assert.Equal(10, catalog.Count); // 7 checkouts + 3 holds persisted to catalogue
        Assert.Contains(catalog, c => c.Id == eligible.CatalogItemId && c.AverageRating == 5.0);
        Assert.Contains(catalog, c => c.LibrarySystem == LibrarySystem.Kpl);
        Assert.Contains(catalog, c => c.LibrarySystem == LibrarySystem.Wpl);
    }

    [Fact]
    public async Task SubdirectoryPathBase_ServesPwaManifestServiceWorkerAndApiUnderBookLook()
    {
        await using var factory = new BookLookWebFactory(pathBase: "/book-look");
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/book-look/");
        Assert.Contains("window.__BOOKLOOK_BASE_PATH__ = \"/book-look\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/book-look/manifest.webmanifest\"", html, StringComparison.Ordinal);

        var manifest = await client.GetStringAsync("/book-look/manifest.webmanifest");
        Assert.Contains("\"start_url\": \"/book-look/\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"scope\": \"/book-look/\"", manifest, StringComparison.Ordinal);

        var sw = await client.GetStringAsync("/book-look/sw.js");
        Assert.Contains("BASE_PATH = '/book-look'", sw, StringComparison.Ordinal);

        var dashboardResp = await client.GetAsync("/book-look/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashboardResp.StatusCode);
    }

    [Fact]
    public async Task HouseholdPassphrase_ProtectsApiUntilAuthenticated()
    {
        await using var factory = new BookLookWebFactory(householdPassphrase: "kitchener-waterloo-books");
        using var client = factory.CreateClient();

        // Unauthenticated API call returns 401
        var unauth = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // Wrong passphrase returns 401
        var badLogin = await client.PostAsJsonAsync("/api/auth/login", new { passphrase = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);

        // Correct passphrase sets cookie and unlocks API
        var goodLogin = await client.PostAsJsonAsync("/api/auth/login", new { passphrase = "kitchener-waterloo-books" });
        Assert.Equal(HttpStatusCode.OK, goodLogin.StatusCode);

        var authedDashboard = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, authedDashboard.StatusCode);
    }
}
