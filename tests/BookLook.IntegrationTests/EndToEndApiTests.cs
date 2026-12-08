using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Domain.Unions;
using BookLook.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BookLook.IntegrationTests;

public sealed class EndToEndApiTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static HttpClient CreateCookieClient(BookLookWebFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        });

    private static async Task<JsonElement> RegisterFamilyAsync(
        HttpClient client,
        string email,
        string password,
        string displayName,
        string familyName,
        string? inviteToken = null,
        string pathBase = "")
    {
        var resp = await client.PostAsJsonAsync($"{pathBase}/api/auth/register", new
        {
            email,
            password,
            displayName,
            familyName,
            inviteToken
        });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
    }

    [Fact]
    public async Task HealthAndOpenApi32Endpoints_ReturnSuccess_AndProtectedApiRequiresAuth()
    {
        await using var factory = new BookLookWebFactory();
        using var client = CreateCookieClient(factory);

        var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var openApi = await client.GetStringAsync("/openapi/v1.json");
        Assert.Contains("\"openapi\": \"3.2", openApi, StringComparison.Ordinal);
        Assert.Contains("/api/auth/mfa/setup", openApi, StringComparison.Ordinal);
        Assert.Contains("/api/dashboard", openApi, StringComparison.Ordinal);

        // Unauthenticated requests to family data are strictly rejected
        var unauthDash = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthDash.StatusCode);

        var unauthMembers = await client.GetAsync("/api/members");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthMembers.StatusCode);
    }

    [Fact]
    public async Task FullFamilyLifecycle_EncryptsCredentialsWithTenantAead_SyncsKplAndWpl_RenewsAndRatesItems()
    {
        await using var factory = new BookLookWebFactory();
        using var client = CreateCookieClient(factory);

        // 0. Register a new family workspace (email + strong password)
        var reg = await RegisterFamilyAsync(
            client,
            "owner@faulkner.test",
            "Library-Books-2026!",
            "Graham",
            "Faulkner Family");

        var devVerifyToken = reg.GetProperty("devVerificationToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(devVerifyToken));

        var verifyResp = await client.PostAsJsonAsync("/api/auth/verify-email", new { token = devVerifyToken });
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);

        // 1. Add KPL and WPL family cards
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

        // 2. Verify full name, card number, and PIN are encrypted at rest with v2 AEAD per-family envelope
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BookLookDbContext>();
            var stored = await db.HouseholdMembers.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == kplMember.MemberId);
            Assert.DoesNotContain(kplFullNamePlain, stored.EncryptedFullName, StringComparison.Ordinal);
            Assert.DoesNotContain("29123000445566", stored.EncryptedCardNumber, StringComparison.Ordinal);
            Assert.DoesNotContain(kplPinPlain, stored.EncryptedPassword, StringComparison.Ordinal);
            Assert.StartsWith("v2:", stored.EncryptedFullName, StringComparison.Ordinal);
            Assert.StartsWith("v2:", stored.EncryptedCardNumber, StringComparison.Ordinal);
            Assert.StartsWith("v2:", stored.EncryptedPassword, StringComparison.Ordinal);
        }

        // 3. Duplicate library card within same family rejected via ASP.NET Core 11 async validation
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

        // 6. Verify Dashboard shows KPL + WPL checkouts, holds ready for pickup, and X-Cache MISS -> HIT
        var dashResp1 = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashResp1.StatusCode);
        Assert.Equal("MISS", dashResp1.Headers.GetValues("X-Cache").Single());
        Assert.Equal("no-store", dashResp1.Headers.CacheControl?.ToString());
        var dashboard = await dashResp1.Content.ReadFromJsonAsync<DashboardResponse>(JsonOptions);
        Assert.NotNull(dashboard);

        var dashResp2 = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashResp2.StatusCode);
        Assert.Equal("HIT", dashResp2.Headers.GetValues("X-Cache").Single());
        Assert.Equal(7, dashboard.Stats.ActiveCheckouts);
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

        // 7. Renew eligible almost-due item -> 200 OK
        var eligible = dashboard.AlmostDueItems.First(i => i.CanRenewNow);
        var renewOkResp = await client.PostAsync($"/api/checkouts/{eligible.Id}/renew", null);
        Assert.Equal(HttpStatusCode.OK, renewOkResp.StatusCode);
        var renewed = await renewOkResp.Content.ReadFromJsonAsync<RenewalSucceeded>(JsonOptions);
        Assert.NotNull(renewed);
        Assert.Equal(eligible.DueDate.AddDays(21), renewed.NewDueDate);

        // 8. Hold-blocked & past-due renewals -> 409 Conflict
        var holdItem = dashboard.AlmostDueItems.First(i => i.HasHoldsByOthers);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/checkouts/{holdItem.Id}/renew", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/checkouts/{dashboard.OverdueItems[0].Id}/renew", null)).StatusCode);

        // 9. Batch renew remaining almost-due items
        var batch = await (await client.PostAsync("/api/checkouts/renew-almost-due", null))
            .Content.ReadFromJsonAsync<BatchRenewalResponse>(JsonOptions);
        Assert.NotNull(batch);
        Assert.Equal(1, batch.RenewedCount);
        Assert.Equal(2, batch.BlockedOrSkippedCount);

        // 10. Feedback validation & persistence
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/checkouts/{eligible.Id}/feedback", new
        {
            wasReadOrUsed = true,
            rating = 5,
            notes = "Whole family loved this!"
        })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/checkouts/{holdItem.Id}/feedback", new
        {
            wasReadOrUsed = false,
            rating = 3
        })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/checkouts/{holdItem.Id}/feedback", new
        {
            wasReadOrUsed = false,
            rating = (int?)null,
            notes = "Returned before finishing"
        })).StatusCode);

        // 11. Verify Catalog endpoint contains all persisted family entries with direct Vega catalogue links
        var catalog = await client.GetFromJsonAsync<List<CatalogItemSummaryDto>>("/api/catalog", JsonOptions);
        Assert.NotNull(catalog);
        Assert.Equal(10, catalog.Count);
        Assert.Contains(catalog, c => c.Id == eligible.CatalogItemId && c.AverageRating == 5.0);
        Assert.All(catalog, c =>
        {
            Assert.NotNull(c.CatalogUrl);
            Assert.Contains("/search/card?id=", c.CatalogUrl, StringComparison.Ordinal);
            Assert.Contains("entityType=FormatGroup", c.CatalogUrl, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task MultiTenantIsolation_PreventsCrossFamilyDataCacheAndMutationLeakage()
    {
        await using var factory = new BookLookWebFactory();
        using var familyAClient = CreateCookieClient(factory);
        using var familyBClient = CreateCookieClient(factory);

        // Register two completely separate families
        await RegisterFamilyAsync(familyAClient, "alice@familya.test", "Alpha-Secret-2026!", "Alice", "Family A");
        await RegisterFamilyAsync(familyBClient, "bob@familyb.test", "Bravo-Secret-2026!", "Bob", "Family B");

        // Family A adds a KPL card, syncs, rates a book 5 stars, and warms its dashboard cache
        var cardAResp = await familyAClient.PostAsJsonAsync("/api/members", new
        {
            displayName = "Alice KPL",
            fullName = "Alice Alpha",
            librarySystem = "Kpl",
            cardNumber = "29123000111111",
            password = "pin-a",
            autoRenewAlmostDue = false
        });
        Assert.Equal(HttpStatusCode.Created, cardAResp.StatusCode);
        var memberA = await cardAResp.Content.ReadFromJsonAsync<MemberCreated>(JsonOptions);
        Assert.NotNull(memberA);

        Assert.Equal(HttpStatusCode.OK, (await familyAClient.PostAsync("/api/members/sync-all", null)).StatusCode);
        var dashA = await familyAClient.GetFromJsonAsync<DashboardResponse>("/api/dashboard", JsonOptions);
        Assert.NotNull(dashA);
        Assert.Equal(4, dashA.Stats.ActiveCheckouts);

        var checkoutA = dashA.AlmostDueItems.First(i => i.CanRenewNow);
        await familyAClient.PutAsJsonAsync($"/api/checkouts/{checkoutA.Id}/feedback", new
        {
            wasReadOrUsed = true,
            rating = 5,
            notes = "Family A private note"
        });

        // Family B MUST see zero members, zero checkouts, zero holds, and zero catalog items (no cache bleed!)
        var dashB = await familyBClient.GetFromJsonAsync<DashboardResponse>("/api/dashboard", JsonOptions);
        Assert.NotNull(dashB);
        Assert.Empty(dashB.Members);
        Assert.Equal(0, dashB.Stats.ActiveCheckouts);
        Assert.Equal(0, dashB.Stats.TotalCatalogItems);

        var catalogB = await familyBClient.GetFromJsonAsync<List<CatalogItemSummaryDto>>("/api/catalog", JsonOptions);
        Assert.NotNull(catalogB);
        Assert.Empty(catalogB);

        // Family B MUST NOT be able to mutate, sync, delete, renew, or rate Family A's records by ID
        Assert.Equal(HttpStatusCode.NotFound, (await familyBClient.PostAsync($"/api/members/{memberA.MemberId}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await familyBClient.DeleteAsync($"/api/members/{memberA.MemberId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await familyBClient.PostAsync($"/api/checkouts/{checkoutA.Id}/renew", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await familyBClient.PutAsJsonAsync($"/api/checkouts/{checkoutA.Id}/feedback", new
        {
            wasReadOrUsed = true,
            rating = 1,
            notes = "Tamper attempt"
        })).StatusCode);

        // Family B CAN register the exact same card number independently (prevents cross-tenant card-existence probing)
        var cardBResp = await familyBClient.PostAsJsonAsync("/api/members", new
        {
            displayName = "Bob KPL",
            fullName = "Bob Bravo",
            librarySystem = "Kpl",
            cardNumber = "29123000111111",
            password = "pin-b",
            autoRenewAlmostDue = false
        });
        Assert.Equal(HttpStatusCode.Created, cardBResp.StatusCode);

        // After Family B syncs the same shared KPL catalog books, Family B's catalog MUST NOT show Family A's 5-star rating!
        Assert.Equal(HttpStatusCode.OK, (await familyBClient.PostAsync("/api/members/sync-all", null)).StatusCode);
        var catalogBAfterSync = await familyBClient.GetFromJsonAsync<List<CatalogItemSummaryDto>>("/api/catalog", JsonOptions);
        Assert.NotNull(catalogBAfterSync);
        Assert.NotEmpty(catalogBAfterSync);
        Assert.All(catalogBAfterSync, item => Assert.Null(item.AverageRating));
    }

    [Fact]
    public async Task MfaTotpLifecycle_EnforcesSecondFactor_BlocksReplay_AndSupportsSingleUseRecoveryCodes()
    {
        await using var factory = new BookLookWebFactory();
        using var client = CreateCookieClient(factory);
        var totpService = factory.Services.GetRequiredService<ITotpService>();
        var timeProvider = factory.Services.GetRequiredService<TimeProvider>();

        await RegisterFamilyAsync(client, "mfa@family.test", "Strong-MFA-Pass-2026!", "Maya", "MFA Family");

        // 1. Start MFA setup -> receives Base32 manual key, otpauth URI, and offline SVG QR code
        var setupResp = await client.PostAsync("/api/auth/mfa/setup", null);
        Assert.Equal(HttpStatusCode.OK, setupResp.StatusCode);
        var setup = await setupResp.Content.ReadFromJsonAsync<MfaSetupResponse>(JsonOptions);
        Assert.NotNull(setup);
        Assert.StartsWith("otpauth://totp/", setup.OtpAuthUri, StringComparison.Ordinal);
        Assert.Contains("<svg ", setup.QrCodeSvg, StringComparison.Ordinal);

        var rawSecret = setup.ManualEntryKey.Replace(" ", string.Empty, StringComparison.Ordinal);
        var validCode = totpService.ComputeCode(rawSecret, timeProvider.GetUtcNow());

        // 2. Confirm MFA setup -> activates MFA and returns 8 single-use recovery codes
        var confirmResp = await client.PostAsJsonAsync("/api/auth/mfa/confirm", new { code = validCode });
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
        var confirmJson = await confirmResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(confirmJson.GetProperty("mfaEnabled").GetBoolean());
        var recoveryCodes = confirmJson.GetProperty("recoveryCodes").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(8, recoveryCodes.Count);

        // 3. Sign out and sign in with email + password -> MUST require MFA, NOT grant dashboard access yet!
        await client.PostAsync("/api/auth/logout", null);

        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "mfa@family.test",
            password = "Strong-MFA-Pass-2026!",
            rememberMe = true
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginJson = await loginResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("mfa_required", loginJson.GetProperty("status").GetString());

        // Pending MFA cookie must NOT authorize protected API routes
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/dashboard")).StatusCode);

        // 4. Replaying the exact same TOTP code used during confirm MUST be rejected (anti-replay)
        var replayResp = await client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            code = validCode,
            isRecoveryCode = false
        });
        Assert.Equal(HttpStatusCode.Unauthorized, replayResp.StatusCode);

        // 5. Completing MFA login with a single-use recovery code succeeds and grants dashboard access
        var recoveryLogin = await client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            code = recoveryCodes[0],
            isRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.OK, recoveryLogin.StatusCode);
        var recoveryJson = await recoveryLogin.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("authenticated", recoveryJson.GetProperty("status").GetString());
        Assert.Equal(7, recoveryJson.GetProperty("remainingRecoveryCodes").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard")).StatusCode);

        // 6. Reusing the same recovery code on a subsequent login MUST fail
        await client.PostAsync("/api/auth/logout", null);
        await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "mfa@family.test",
            password = "Strong-MFA-Pass-2026!"
        });
        var reusedRecovery = await client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            code = recoveryCodes[0],
            isRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.Unauthorized, reusedRecovery.StatusCode);

        // 7. Second recovery code succeeds, then disable MFA cleanly
        var secondRecovery = await client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            code = recoveryCodes[1],
            isRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.OK, secondRecovery.StatusCode);

        var disableResp = await client.PostAsJsonAsync("/api/auth/mfa/disable", new
        {
            currentPassword = "Strong-MFA-Pass-2026!",
            code = recoveryCodes[2],
            isRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.OK, disableResp.StatusCode);
    }

    [Fact]
    public async Task AccountLockout_And_SecurityStampRevocation_ProtectAgainstBruteForceAndStolenSessions()
    {
        await using var factory = new BookLookWebFactory();
        using var device1 = CreateCookieClient(factory);
        using var device2 = CreateCookieClient(factory);

        await RegisterFamilyAsync(device1, "sec@family.test", "Initial-Secret-2026!", "Sam", "Security Family");

        // Sign in on device2 as well
        var d2Login = await device2.PostAsJsonAsync("/api/auth/login", new
        {
            email = "sec@family.test",
            password = "Initial-Secret-2026!"
        });
        Assert.Equal(HttpStatusCode.OK, d2Login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await device2.GetAsync("/api/dashboard")).StatusCode);

        // Device 1 changes password -> SecurityStamp rotates -> Device 2's cookie is IMMEDIATELY invalidated!
        var cpResp = await device1.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = "Initial-Secret-2026!",
            newPassword = "Rotated-Secret-2026!"
        });
        Assert.Equal(HttpStatusCode.OK, cpResp.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await device1.GetAsync("/api/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await device2.GetAsync("/api/dashboard")).StatusCode);

        // 5 consecutive bad passwords trigger temporary lockout (429 TooManyRequests)
        using var attacker = CreateCookieClient(factory);
        for (var i = 0; i < 4; i++)
        {
            var bad = await attacker.PostAsJsonAsync("/api/auth/login", new
            {
                email = "sec@family.test",
                password = $"Wrong-Pass-{i}!"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }

        var fifthBad = await attacker.PostAsJsonAsync("/api/auth/login", new
        {
            email = "sec@family.test",
            password = "Wrong-Pass-5!"
        });
        Assert.Equal(HttpStatusCode.TooManyRequests, fifthBad.StatusCode);
    }

    [Fact]
    public async Task FamilyInvitation_DataExport_And_FamilyDeletion_WorkEndToEnd()
    {
        await using var factory = new BookLookWebFactory();
        using var ownerClient = CreateCookieClient(factory);
        using var partnerClient = CreateCookieClient(factory);

        await RegisterFamilyAsync(ownerClient, "parent1@home.test", "Parent-One-2026!", "Parent One", "Home Family");

        // Owner adds a card
        Assert.Equal(HttpStatusCode.Created, (await ownerClient.PostAsJsonAsync("/api/members", new
        {
            displayName = "Shared KPL",
            fullName = "Parent One",
            librarySystem = "Kpl",
            cardNumber = "29123000998877",
            password = "secret-pin-9988"
        })).StatusCode);

        // Owner invites partner
        var inviteResp = await ownerClient.PostAsJsonAsync("/api/account/invitations", new
        {
            email = "parent2@home.test",
            role = "Member"
        });
        Assert.Equal(HttpStatusCode.Created, inviteResp.StatusCode);
        var inviteJson = await inviteResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var inviteToken = inviteJson.GetProperty("devInviteToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(inviteToken));

        // Partner registers with invite token and immediately sees the shared family's library card!
        await RegisterFamilyAsync(
            partnerClient,
            "parent2@home.test",
            "Parent-Two-2026!",
            "Parent Two",
            "",
            inviteToken);

        var partnerMembers = await partnerClient.GetFromJsonAsync<List<MemberDto>>("/api/members", JsonOptions);
        Assert.NotNull(partnerMembers);
        var sharedCard = Assert.Single(partnerMembers);
        Assert.Equal("Shared KPL", sharedCard.DisplayName);

        // Account overview endpoint returns both users and audit log cleanly
        var overview = await ownerClient.GetFromJsonAsync<AccountOverviewResponse>("/api/account", JsonOptions);
        Assert.NotNull(overview);
        Assert.Equal(2, overview.FamilyUsers.Count);
        Assert.NotEmpty(overview.RecentAuditEvents);

        // Export JSON contains masked card number and NEVER contains plaintext PIN or card number
        var exportJson = await ownerClient.GetStringAsync("/api/account/export");
        Assert.DoesNotContain("secret-pin-9988", exportJson, StringComparison.Ordinal);
        Assert.DoesNotContain("29123000998877", exportJson, StringComparison.Ordinal);

        var exportDto = JsonSerializer.Deserialize<FamilyExportDto>(exportJson, JsonOptions);
        Assert.NotNull(exportDto);
        Assert.Equal("Home Family", exportDto.FamilyName);
        Assert.Equal("••••8877", Assert.Single(exportDto.LibraryCards).MaskedCardNumber);

        // Owner deletes entire family workspace -> both sessions are invalidated & data is erased
        var delResp = await ownerClient.PostAsJsonAsync("/api/account/delete", new
        {
            currentPassword = "Parent-One-2026!",
            deleteEntireFamily = true
        });
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ownerClient.GetAsync("/api/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await partnerClient.GetAsync("/api/dashboard")).StatusCode);
    }

    [Fact]
    public async Task SubdirectoryPathBase_ServesPwaManifestServiceWorkerAndProtectedApiUnderBookLook()
    {
        await using var factory = new BookLookWebFactory(pathBase: "/book-look");
        using var client = CreateCookieClient(factory);

        var html = await client.GetStringAsync("/book-look/");
        Assert.Contains("window.__BOOKLOOK_BASE_PATH__ = \"/book-look\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/book-look/manifest.webmanifest\"", html, StringComparison.Ordinal);

        var manifest = await client.GetStringAsync("/book-look/manifest.webmanifest");
        Assert.Contains("\"start_url\": \"/book-look/\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"scope\": \"/book-look/\"", manifest, StringComparison.Ordinal);

        var sw = await client.GetStringAsync("/book-look/sw.js");
        Assert.Contains("BASE_PATH = '/book-look'", sw, StringComparison.Ordinal);

        await RegisterFamilyAsync(client, "sub@path.test", "Subpath-Secret-2026!", "Pat", "Subpath Family", pathBase: "/book-look");
        var dashboardResp = await client.GetAsync("/book-look/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashboardResp.StatusCode);
    }

    [Fact]
    public async Task PasswordResetFlow_IsAntiEnumeration_RevokesOldSessions_AndRejectsTokenReuse()
    {
        await using var factory = new BookLookWebFactory();
        using var existingSessionClient = CreateCookieClient(factory);
        using var anonClient = CreateCookieClient(factory);

        await RegisterFamilyAsync(existingSessionClient, "resetme@family.test", "Old-Secret-Pass-2026!", "Taylor", "Reset Family");
        Assert.Equal(HttpStatusCode.OK, (await existingSessionClient.GetAsync("/api/dashboard")).StatusCode);

        // Unknown email still returns 200 OK with no token (anti-enumeration)
        var unknownForgot = await anonClient.PostAsJsonAsync("/api/auth/forgot-password", new { email = "nobody@nowhere.test" });
        Assert.Equal(HttpStatusCode.OK, unknownForgot.StatusCode);
        var unknownJson = await unknownForgot.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(JsonValueKind.Null, unknownJson.GetProperty("devResetToken").ValueKind);

        // Known email returns 200 OK and dispatches reset token
        var knownForgot = await anonClient.PostAsJsonAsync("/api/auth/forgot-password", new { email = "resetme@family.test" });
        Assert.Equal(HttpStatusCode.OK, knownForgot.StatusCode);
        var knownJson = await knownForgot.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var resetToken = knownJson.GetProperty("devResetToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(resetToken));

        // Weak password rejected
        var weakReset = await anonClient.PostAsJsonAsync("/api/auth/reset-password", new
        {
            token = resetToken,
            newPassword = "alllowercaseonly"
        });
        Assert.Equal(HttpStatusCode.BadRequest, weakReset.StatusCode);

        // Strong password succeeds
        var okReset = await anonClient.PostAsJsonAsync("/api/auth/reset-password", new
        {
            token = resetToken,
            newPassword = "Brand-New-Secret-2026!"
        });
        Assert.Equal(HttpStatusCode.OK, okReset.StatusCode);

        // Previous session cookie is immediately invalidated via SecurityStamp rotation
        Assert.Equal(HttpStatusCode.Unauthorized, (await existingSessionClient.GetAsync("/api/dashboard")).StatusCode);

        // Reusing the same reset token fails
        var reuseReset = await anonClient.PostAsJsonAsync("/api/auth/reset-password", new
        {
            token = resetToken,
            newPassword = "Another-Secret-2026!"
        });
        Assert.Equal(HttpStatusCode.BadRequest, reuseReset.StatusCode);

        // Signing in with the new password succeeds
        var loginNew = await anonClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = "resetme@family.test",
            password = "Brand-New-Secret-2026!"
        });
        Assert.Equal(HttpStatusCode.OK, loginNew.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/api/dashboard")).StatusCode);
    }
}
