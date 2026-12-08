using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Html.Dom;
using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using BookLook.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Libraries;

/// <summary>
/// Live adapter for Kitchener Public Library (<c>kpl-kitch.ca.iiivega.com</c>) and Waterloo Public Library
/// (<c>wpl-kitch.ca.iiivega.com</c>) using Keycloak OIDC + PKCE (<c>auth.ca.iiivega.com/auth/realms/kitch</c>),
/// the shared III CAS login (<c>books.kpl.org/iii/cas/login</c>), and the Vega Discover Patron API
/// (<c>https://ca.iiivega.com/api/search-result/patrons/me/...</c>).
/// </summary>
public sealed class VegaCasCatalogClient(
    LibrarySystem librarySystem,
    IOptions<BookLookOptions> options,
    TimeProvider timeProvider,
    ILogger<VegaCasCatalogClient> logger) : ILibraryCatalogClient
{
    private const int MaxRedirects = 12;

    public LibrarySystem LibrarySystem => librarySystem;

    private string PortalBaseUrl => (librarySystem == LibrarySystem.Kpl
        ? options.Value.KplBaseUrl
        : options.Value.WplBaseUrl).TrimEnd('/');

    private string CustomerDomain => new Uri(PortalBaseUrl).Host;

    private string VegaApiBaseUrl => options.Value.VegaApiBaseUrl.TrimEnd('/');

    public async Task<LibraryFetchResult> FetchCheckoutsAsync(
        LibraryCredentials credentials,
        CancellationToken cancellationToken = default)
    {
        var portalBaseUrl = PortalBaseUrl;
        using var authHandler = CreateManualRedirectHandler();
        using var authHttp = CreateHttpClient(authHandler);

        try
        {
            var (accessToken, authError) = await AuthenticateAndGetAccessTokenAsync(
                authHttp,
                credentials,
                portalBaseUrl,
                cancellationToken);

            if (authError is not null || string.IsNullOrWhiteSpace(accessToken))
            {
                return authError ?? new LibraryClientError(
                    $"Failed to obtain an access token from {librarySystem.DisplayName()}.",
                    IsAuthenticationFailure: true);
            }

            using var apiHandler = CreateApiHandler();
            using var apiHttp = CreateVegaApiClient(apiHandler, accessToken, CustomerDomain);
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);

            // 1. Fetch Patron Profile first (api-version: 2) so we can attach iii-user-home-library-code if returned
            var (profile, homeLibraryCode) = await TryFetchProfileAsync(apiHttp, cancellationToken);
            if (!string.IsNullOrWhiteSpace(homeLibraryCode))
            {
                apiHttp.DefaultRequestHeaders.TryAddWithoutValidation("iii-user-home-library-code", homeLibraryCode);
            }

            // 2. Fetch Checkouts (api-version: 1 is required by Vega's API gateway)
            using var checkoutsReq = CreateVegaRequest(HttpMethod.Get, "/api/search-result/patrons/me/checkouts", "1");
            using var checkoutsResponse = await apiHttp.SendAsync(checkoutsReq, cancellationToken);

            if (checkoutsResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new LibraryClientError(
                    $"{librarySystem.DisplayName()} rejected the authenticated session. Please verify your name, library card number, and PIN.",
                    IsAuthenticationFailure: true);
            }

            if (!checkoutsResponse.IsSuccessStatusCode)
            {
                var errSnippet = await checkoutsResponse.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning(
                    "Vega checkouts API returned HTTP {StatusCode} for {Library}. Body: {Snippet}",
                    (int)checkoutsResponse.StatusCode,
                    librarySystem.ShortCode(),
                    errSnippet.Length > 300 ? errSnippet[..300] : errSnippet);
                return new LibraryClientError(
                    $"{librarySystem.DisplayName()} returned HTTP {(int)checkoutsResponse.StatusCode} while loading checkouts.");
            }

            var checkoutsPayload = await checkoutsResponse.Content.ReadAsStringAsync(cancellationToken);
            var checkouts = ParseVegaCheckoutsJson(checkoutsPayload, portalBaseUrl, today);

            logger.LogInformation(
                "Fetched {Count} checkout(s) from {Library} Vega API.",
                checkouts.Count,
                librarySystem.ShortCode());

            // 3. Fetch Holds & Fines (best-effort so checkout sync still succeeds if optional calls fail)
            var holds = await TryFetchHoldsAsync(apiHttp, portalBaseUrl, cancellationToken);
            if (profile?.FinesBalance is null)
            {
                var finesBalance = await TryFetchFinesBalanceAsync(apiHttp, cancellationToken);
                if (finesBalance is not null)
                {
                    profile = new RemoteAccountProfile(profile?.HomeLibrary, profile?.CardExpiresOn, finesBalance);
                }
            }

            // 4. Enrich checkouts & holds with Author, ISBN, CallNumber, Publisher, Year, and Cover from Vega FormatGroup API
            var (enrichedCheckouts, enrichedHolds) = await EnrichWithCatalogMetadataAsync(
                apiHttp,
                checkouts,
                holds,
                cancellationToken);

            return new LibraryCheckoutsFetched(enrichedCheckouts, timeProvider.GetUtcNow(), enrichedHolds, profile);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Network error connecting to {Library}.", librarySystem.ShortCode());
            return new LibraryClientError($"Could not reach {librarySystem.DisplayName()}: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new LibraryClientError($"Timed out waiting for {librarySystem.DisplayName()} to respond.");
        }
    }

    public async Task<LibraryRenewResult> RenewItemAsync(
        LibraryCredentials credentials,
        string externalCheckoutId,
        CancellationToken cancellationToken = default)
    {
        var portalBaseUrl = PortalBaseUrl;
        using var authHandler = CreateManualRedirectHandler();
        using var authHttp = CreateHttpClient(authHandler);

        try
        {
            var (accessToken, authError) = await AuthenticateAndGetAccessTokenAsync(
                authHttp,
                credentials,
                portalBaseUrl,
                cancellationToken);

            if (authError is not null || string.IsNullOrWhiteSpace(accessToken))
            {
                return authError ?? new LibraryClientError(
                    $"{librarySystem.DisplayName()} authentication failed during renewal.",
                    IsAuthenticationFailure: true);
            }

            using var apiHandler = CreateApiHandler();
            using var apiHttp = CreateVegaApiClient(apiHandler, accessToken, CustomerDomain);

            using var renewReq = CreateVegaRequest(
                HttpMethod.Post,
                $"/api/search-result/patrons/me/checkouts/{Uri.EscapeDataString(externalCheckoutId)}/renew",
                "1");
            using var response = await apiHttp.SendAsync(renewReq, cancellationToken);
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new LibraryClientError($"{librarySystem.DisplayName()} authentication failed during renewal.", true);
            }

            return ParseRenewalResponseJson(payload, response.IsSuccessStatusCode);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Network error renewing item at {Library}.", librarySystem.ShortCode());
            return new LibraryClientError($"Could not reach {librarySystem.DisplayName()} during renewal: {ex.Message}");
        }
    }

    private async Task<(string? AccessToken, LibraryClientError? Error)> AuthenticateAndGetAccessTokenAsync(
        HttpClient http,
        LibraryCredentials credentials,
        string portalBaseUrl,
        CancellationToken cancellationToken)
    {
        var realmBase = options.Value.KeycloakRealmBaseUrl.TrimEnd('/');
        var clientId = options.Value.KeycloakClientId;
        var redirectUri = $"{portalBaseUrl}/portal";

        var state = CreateUrlSafeToken(24);
        var codeVerifier = CreateUrlSafeToken(48);
        var codeChallenge = ComputeS256Challenge(codeVerifier);

        // Step 1: Start OIDC authorization code + PKCE flow with kc_idp_hint=cas so Keycloak jumps directly to books.kpl.org/iii/cas/login
        var authorizeUri = new Uri(
            $"{realmBase}/protocol/openid-connect/auth" +
            $"?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            "&response_type=code" +
            "&scope=openid" +
            $"&state={Uri.EscapeDataString(state)}" +
            $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
            "&code_challenge_method=S256" +
            "&kc_idp_hint=cas");

        var (casResponse, casPageUri) = await FollowRedirectsUntilAsync(
            http,
            authorizeUri,
            stopPredicate: (_, _) => false,
            cancellationToken);

        using (casResponse)
        {
            var casHtml = await casResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!LooksLikeCasLoginPage(casPageUri, casHtml))
            {
                logger.LogWarning(
                    "Expected III CAS login page for {Library}, but landed on {Host}{Path} (HTTP {StatusCode}).",
                    librarySystem.ShortCode(),
                    casPageUri.Host,
                    casPageUri.AbsolutePath,
                    (int)casResponse.StatusCode);
                return (null, new LibraryClientError(
                    $"Could not reach the {librarySystem.DisplayName()} login page (landed on {casPageUri.Host})."));
            }

            // Step 2: Parse CAS login form (lt, _eventId, name, code, pin) — never log credential values
            var submission = await BuildCasFormSubmissionAsync(casHtml, casPageUri, credentials, cancellationToken);
            if (submission is null)
            {
                return (null, new LibraryClientError(
                    $"Could not parse the {librarySystem.DisplayName()} CAS login form."));
            }

            // Step 3: Submit CAS form and follow redirects until Keycloak redirects back to /portal?code=...
            using var formContent = new FormUrlEncodedContent(submission.Fields);
            using var postResponse = await http.PostAsync(submission.ActionUri, formContent, cancellationToken);

            var (finalResponse, finalUri, authCode) = await FollowPostRedirectsForCodeAsync(
                http,
                postResponse,
                submission.ActionUri,
                redirectUri,
                cancellationToken);

            using (finalResponse)
            {
                if (string.IsNullOrWhiteSpace(authCode))
                {
                    var body = await finalResponse.Content.ReadAsStringAsync(cancellationToken);
                    var isAuthErr = IsCasAuthFailure(finalUri, body) ||
                                    finalResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

                    logger.LogWarning(
                        "CAS login did not yield an OIDC code for {Library}; final URL {Host}{Path} (HTTP {StatusCode}).",
                        librarySystem.ShortCode(),
                        finalUri.Host,
                        finalUri.AbsolutePath,
                        (int)finalResponse.StatusCode);

                    return (null, new LibraryClientError(
                        isAuthErr
                            ? $"Invalid {librarySystem.DisplayName()} First & Last Name, library card number, or PIN."
                            : $"{librarySystem.DisplayName()} login did not complete (landed on {finalUri.Host}).",
                        IsAuthenticationFailure: isAuthErr));
                }
            }

            // Step 4: Exchange OIDC authorization code + PKCE verifier for a Bearer access token
            using var tokenRequest = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["code"] = authCode,
                ["code_verifier"] = codeVerifier
            });

            using var tokenResponse = await http.PostAsync(
                new Uri($"{realmBase}/protocol/openid-connect/token"),
                tokenRequest,
                cancellationToken);

            var tokenJson = await tokenResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!tokenResponse.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Keycloak token exchange returned HTTP {StatusCode} for {Library}.",
                    (int)tokenResponse.StatusCode,
                    librarySystem.ShortCode());
                return (null, new LibraryClientError(
                    $"{librarySystem.DisplayName()} token exchange failed (HTTP {(int)tokenResponse.StatusCode})."));
            }

            using var tokenDoc = JsonDocument.Parse(tokenJson);
            var accessToken = LibraryParsingHelpers.GetStringProperty(tokenDoc.RootElement, "access_token");
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return (null, new LibraryClientError($"{librarySystem.DisplayName()} token response did not include access_token."));
            }

            return (accessToken, null);
        }
    }

    private static async Task<(HttpResponseMessage Response, Uri CurrentUri)> FollowRedirectsUntilAsync(
        HttpClient http,
        Uri startUri,
        Func<Uri, HttpResponseMessage, bool> stopPredicate,
        CancellationToken cancellationToken)
    {
        var currentUri = startUri;
        for (var i = 0; i < MaxRedirects; i++)
        {
            var response = await http.GetAsync(currentUri, cancellationToken);
            if (stopPredicate(currentUri, response) || !IsRedirect(response.StatusCode) || response.Headers.Location is null)
            {
                return (response, currentUri);
            }

            var nextUri = response.Headers.Location.IsAbsoluteUri
                ? response.Headers.Location
                : new Uri(currentUri, response.Headers.Location);
            response.Dispose();
            currentUri = nextUri;
        }

        throw new HttpRequestException("Exceeded maximum redirect hops while initiating library login.");
    }

    private static async Task<(HttpResponseMessage FinalResponse, Uri FinalUri, string? AuthCode)> FollowPostRedirectsForCodeAsync(
        HttpClient http,
        HttpResponseMessage initialResponse,
        Uri initialUri,
        string expectedRedirectUri,
        CancellationToken cancellationToken)
    {
        var currentResponse = initialResponse;
        var currentUri = initialUri;
        var ownsCurrent = false; // caller owns initialResponse

        for (var i = 0; i < MaxRedirects; i++)
        {
            if (IsRedirect(currentResponse.StatusCode) && currentResponse.Headers.Location is { } location)
            {
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);

                if (nextUri.AbsoluteUri.StartsWith(expectedRedirectUri, StringComparison.OrdinalIgnoreCase))
                {
                    var code = ExtractQueryOrFragmentParam(nextUri, "code");
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        return (ownsCurrent ? currentResponse : new HttpResponseMessage(HttpStatusCode.OK), nextUri, code);
                    }
                }

                if (ownsCurrent)
                {
                    currentResponse.Dispose();
                }

                currentResponse = await http.GetAsync(nextUri, cancellationToken);
                ownsCurrent = true;
                currentUri = nextUri;
                continue;
            }

            // Not a redirect; check if we already landed on redirectUri with ?code=
            var landedCode = ExtractQueryOrFragmentParam(currentUri, "code");
            if (!ownsCurrent)
            {
                var cloneBody = await currentResponse.Content.ReadAsStringAsync(cancellationToken);
                var copy = new HttpResponseMessage(currentResponse.StatusCode)
                {
                    Content = new StringContent(cloneBody, Encoding.UTF8, "text/html")
                };
                return (copy, currentUri, landedCode);
            }

            return (currentResponse, currentUri, landedCode);
        }

        throw new HttpRequestException("Exceeded maximum redirect hops after library login submission.");
    }

    private async Task<IReadOnlyList<RemoteHoldItem>?> TryFetchHoldsAsync(
        HttpClient apiHttp,
        string portalBaseUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            using var holdsReq = CreateVegaRequest(HttpMethod.Get, "/api/search-result/patrons/me/holds?placedHoldIds=", "1");
            using var response = await apiHttp.SendAsync(holdsReq, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Vega holds endpoint returned HTTP {StatusCode} for {Library}.",
                    (int)response.StatusCode,
                    librarySystem.ShortCode());
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseVegaHoldsJson(json, portalBaseUrl);
            var readyCount = parsed.Count(h => h.Status == HoldStatus.ReadyForPickup);

            logger.LogInformation(
                "Fetched {Count} hold(s) ({ReadyCount} ready for pickup) from {Library} Vega API.",
                parsed.Count,
                readyCount,
                librarySystem.ShortCode());

            return parsed;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Optional holds fetch failed for {Library}.", librarySystem.ShortCode());
            return null;
        }
    }

    private async Task<(RemoteAccountProfile? Profile, string? HomeLibraryCode)> TryFetchProfileAsync(
        HttpClient apiHttp,
        CancellationToken cancellationToken)
    {
        try
        {
            using var req = CreateVegaRequest(HttpMethod.Get, "/api/search-result/patrons/me", "2");
            using var response = await apiHttp.SendAsync(req, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogDebug("Vega profile endpoint returned HTTP {StatusCode} for {Library}.", (int)response.StatusCode, librarySystem.ShortCode());
                return (null, null);
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseVegaProfileJson(json);
            var homeCode = TryExtractHomeLibraryCode(json);
            return (parsed, homeCode);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Optional patron profile fetch failed for {Library}.", librarySystem.ShortCode());
            return (null, null);
        }
    }

    private async Task<decimal?> TryFetchFinesBalanceAsync(
        HttpClient apiHttp,
        CancellationToken cancellationToken)
    {
        try
        {
            using var finesReq = CreateVegaRequest(HttpMethod.Get, "/api/search-result/gates/patrons/me/fines", "1");
            using var finesResp = await apiHttp.SendAsync(finesReq, cancellationToken);

            if (!finesResp.IsSuccessStatusCode)
            {
                return null;
            }

            var finesJson = await finesResp.Content.ReadAsStringAsync(cancellationToken);
            return ParseVegaFinesTotalJson(finesJson);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Optional fines fetch failed for {Library}.", librarySystem.ShortCode());
            return null;
        }
    }

    private static string? TryExtractHomeLibraryCode(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var patron = GetNestedObject(root, "patron", "profile", "user") ?? root;
        return LibraryParsingHelpers.GetStringProperty(patron, "homeLibraryCode", "homeBranchCode", "locationCode")
            ?? GetNestedString(patron, "homeLibrary", "code", "id")
            ?? LibraryParsingHelpers.GetStringProperty(root, "homeLibraryCode", "homeBranchCode");
    }

    public sealed record CasFormSubmission(Uri ActionUri, Dictionary<string, string> Fields);

    /// <summary>
    /// Parses the shared KPL/WPL Innovative Interfaces CAS login HTML page and constructs the form payload
    /// preserving all hidden anti-CSRF tokens (<c>lt</c>, <c>execution</c>, <c>_eventId</c>) while populating
    /// First and Last Name (<c>name</c>), Library Card Number without spaces (<c>code</c>), and PIN (<c>pin</c>).
    /// </summary>
    public static async Task<CasFormSubmission?> BuildCasFormSubmissionAsync(
        string loginHtml,
        Uri pageUri,
        LibraryCredentials credentials,
        CancellationToken cancellationToken = default)
    {
        var context = BrowsingContext.New(Configuration.Default);
        var document = await context.OpenAsync(req => req.Content(loginHtml), cancellationToken);

        var form = document.Forms.FirstOrDefault(f =>
            f.QuerySelector("input[name='code'], input[name='pin'], input[name='name'], input[type='password']") is not null)
            ?? (document.Forms.Length > 0 ? document.Forms[0] : null);

        if (form is null)
        {
            return null;
        }

        var actionAttr = form.GetAttribute("action");
        var actionUri = string.IsNullOrWhiteSpace(actionAttr)
            ? pageUri
            : new Uri(pageUri, actionAttr);

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var input in form.QuerySelectorAll("input").OfType<IHtmlInputElement>())
        {
            var inputName = input.Name;
            if (string.IsNullOrWhiteSpace(inputName))
            {
                continue;
            }

            if (string.Equals(input.Type, "hidden", StringComparison.OrdinalIgnoreCase))
            {
                fields[inputName] = input.Value ?? string.Empty;
            }
        }

        var normalizedCard = new string([.. credentials.CardNumber.Trim().Where(c => !char.IsWhiteSpace(c))]);
        var fullName = credentials.FullName.Trim();

        var nameField = FindFieldName(form, ["name", "patronName", "fullname"]) ?? "name";
        var codeField = FindFieldName(form, ["code", "barcode", "username", "cardNumber"]) ?? "code";
        var pinField = FindFieldName(form, ["pin", "password", "passcode"]) ?? "pin";

        fields[nameField] = fullName;
        fields[codeField] = normalizedCard;
        fields[pinField] = credentials.Password;

        if (!fields.ContainsKey("_eventId"))
        {
            fields["_eventId"] = "submit";
        }

        return new CasFormSubmission(actionUri, fields);
    }

    public static IReadOnlyList<RemoteCheckoutItem> ParseVegaCheckoutsJson(
        string json,
        string baseUrl,
        DateOnly fallbackToday)
    {
        using var doc = JsonDocument.Parse(json);
        if (!TryGetJsonArray(doc.RootElement, out var array, "checkouts", "items", "data"))
        {
            return [];
        }

        List<RemoteCheckoutItem> results = [with(capacity: array.GetArrayLength())];

        foreach (var entry in array.EnumerateArray())
        {
            var meta = GetNestedObject(entry, "bib", "record", "resource", "item", "metadata") ?? entry;

            var title = LibraryParsingHelpers.GetStringProperty(entry, "title", "displayTitle", "name")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "title", "displayTitle", "name")
                ?? "Untitled Item";

            var checkoutId = GetFlexibleId(entry, "checkoutId", "id", "itemId", "barcode")
                ?? $"vega-{title.GetHashCode(StringComparison.OrdinalIgnoreCase):X8}";
            var catalogId = GetFlexibleId(entry, "bibId", "catalogId", "recordId", "workId", "ilsRecordId")
                ?? GetFlexibleId(meta, "bibId", "id", "recordId", "workId")
                ?? checkoutId;

            var author = LibraryParsingHelpers.GetStringProperty(entry, "author", "primaryAuthor", "creator")
                ?? GetNestedString(entry, "primaryAgent", "label", "name")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "author", "primaryAuthor", "creator")
                ?? GetNestedString(meta, "primaryAgent", "label", "name");
            if (author is not null)
            {
                author = CleanAuthorLabel(author);
            }

            var format = LibraryParsingHelpers.GetStringProperty(entry, "format", "materialType", "mediaType", "materialTypeName")
                ?? GetNestedString(entry, "materialType", "name", "displayName", "label")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "format", "materialType", "mediaType");

            var isbn = LibraryParsingHelpers.GetStringProperty(entry, "isbn", "isbn13")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "isbn", "isbn13");
            var callNumber = LibraryParsingHelpers.GetStringProperty(entry, "callNumber")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "callNumber");
            var publisher = LibraryParsingHelpers.GetStringProperty(entry, "publisher")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "publisher");
            var pubYear = LibraryParsingHelpers.GetIntProperty(entry, "publicationYear", "year")
                ?? LibraryParsingHelpers.GetIntProperty(meta, "publicationYear", "year");
            var coverUrl = LibraryParsingHelpers.GetStringProperty(entry, "coverImageUrl", "coverUrl", "jacketUrl", "imageUrl")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "coverImageUrl", "coverUrl", "jacketUrl");
            var resourceId = GetFlexibleId(meta, "id") ?? catalogId;
            var entityType = LibraryParsingHelpers.GetStringProperty(meta, "type", "entityType")
                ?? LibraryParsingHelpers.GetStringProperty(entry, "entityType")
                ?? "FormatGroup";
            var catalogUrl = LibraryParsingHelpers.GetStringProperty(entry, "catalogUrl", "recordUrl")
                ?? $"{baseUrl}/search/card?id={Uri.EscapeDataString(resourceId)}&entityType={Uri.EscapeDataString(entityType)}";

            var checkedOutOn = LibraryParsingHelpers.TryParseLibraryDate(
                LibraryParsingHelpers.GetStringProperty(entry, "checkOutDate", "checkedOutDate", "checkoutDate", "outDate", "dateCheckedOut"));
            var dueDate = LibraryParsingHelpers.TryParseLibraryDate(
                LibraryParsingHelpers.GetStringProperty(entry, "dueDate", "due", "dateDue"))
                ?? fallbackToday.AddDays(14);

            var renewals = LibraryParsingHelpers.GetIntProperty(entry, "renewalCount", "numberOfRenewals", "renewalsUsed", "renewals") ?? 0;
            var rawMaxRenewals = LibraryParsingHelpers.GetIntProperty(entry, "maxRenewals", "renewalLimit", "maxNumberOfRenewals");
            // Vega Discover returns 0 when no fixed renewal cap is reported; only treat positive numbers as a hard cap.
            var maxRenewals = rawMaxRenewals is > 0 ? rawMaxRenewals : null;
            var statusMessage = LibraryParsingHelpers.GetStringProperty(
                entry,
                "renewalMessage",
                "statusMessage",
                "blockReason",
                "cannotRenewReason",
                "renewalErrorMessage");

            var holdCount = LibraryParsingHelpers.GetIntProperty(entry, "holdCount", "holdsCount", "requestsCount", "numberOfHolds") ?? 0;
            var hasHolds = LibraryParsingHelpers.GetBoolProperty(entry, "hasHolds", "hasHoldsByOthers", "onHoldForAnother", "isHeld")
                ?? (holdCount > 0 || LibraryParsingHelpers.IndicatesHoldByOthers(statusMessage));

            var isRenewable = LibraryParsingHelpers.GetBoolProperty(entry, "canRenew", "isRenewable", "renewable", "allowRenewal")
                ?? (!hasHolds && dueDate >= fallbackToday && (maxRenewals is null || renewals < maxRenewals));

            results.Add(new RemoteCheckoutItem(
                ExternalCheckoutId: checkoutId,
                ExternalCatalogId: catalogId,
                Title: title,
                Author: author,
                MediaType: LibraryParsingHelpers.InferMediaType(format),
                Isbn: isbn,
                CallNumber: callNumber,
                Publisher: publisher,
                PublicationYear: pubYear,
                CoverImageUrl: coverUrl,
                CatalogUrl: catalogUrl,
                CheckedOutOn: checkedOutOn,
                DueDate: dueDate,
                RenewalCount: renewals,
                MaxRenewals: maxRenewals,
                HasHoldsByOthers: hasHolds,
                IsRenewable: isRenewable && !hasHolds,
                RenewalBlockReason: hasHolds
                    ? statusMessage ?? "Another patron has a hold on this item."
                    : statusMessage));
        }

        return results;
    }

    public static IReadOnlyList<RemoteHoldItem> ParseVegaHoldsJson(string json, string baseUrl)
    {
        using var doc = JsonDocument.Parse(json);
        if (!TryGetJsonArray(doc.RootElement, out var array, "holds", "items", "requests", "data"))
        {
            return [];
        }

        List<RemoteHoldItem> results = [with(capacity: array.GetArrayLength())];

        foreach (var entry in array.EnumerateArray())
        {
            var meta = GetNestedObject(entry, "bib", "record", "resource", "item", "metadata") ?? entry;

            var title = LibraryParsingHelpers.GetStringProperty(entry, "title", "displayTitle", "name")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "title", "displayTitle", "name")
                ?? "Untitled Hold";
            var holdId = GetFlexibleId(entry, "holdId", "requestId", "id")
                ?? $"hold-{title.GetHashCode(StringComparison.OrdinalIgnoreCase):X8}";
            var catalogId = GetFlexibleId(entry, "bibId", "catalogId", "recordId", "workId", "ilsRecordId")
                ?? GetFlexibleId(meta, "bibId", "id", "recordId", "workId")
                ?? holdId;
            var author = LibraryParsingHelpers.GetStringProperty(entry, "author", "primaryAuthor", "creator")
                ?? GetNestedString(entry, "primaryAgent", "label", "name")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "author", "primaryAuthor", "creator")
                ?? GetNestedString(meta, "primaryAgent", "label", "name");
            if (author is not null)
            {
                author = CleanAuthorLabel(author);
            }
            var format = LibraryParsingHelpers.GetStringProperty(entry, "format", "materialType", "mediaType")
                ?? GetNestedString(entry, "materialType", "name", "displayName")
                ?? LibraryParsingHelpers.GetStringProperty(meta, "format", "materialType");

            var statusRaw = LibraryParsingHelpers.GetStringProperty(entry, "status", "holdStatus", "statusMessage", "statusCode")
                ?? GetNestedString(entry, "status", "name", "code", "label");
            var pickupLocation = LibraryParsingHelpers.GetStringProperty(entry, "pickupLocation", "pickupBranch", "location", "branch", "pickupLocationName")
                ?? GetNestedString(entry, "pickupLocation", "name", "displayName", "label")
                ?? GetNestedString(entry, "location", "name", "displayName", "label");
            var pickupBy = LibraryParsingHelpers.TryParseLibraryDate(
                LibraryParsingHelpers.GetStringProperty(entry, "pickupByDate", "expirationDate", "holdExpirationDate", "notNeededAfterDate", "neededBy", "pickupDate"));
            var placedOn = LibraryParsingHelpers.TryParseLibraryDate(
                LibraryParsingHelpers.GetStringProperty(entry, "placedDate", "requestDate", "createdDate", "placed"));
            var queuePosition = LibraryParsingHelpers.GetIntProperty(entry, "queuePosition", "priority", "position", "holdQueuePosition");
            var isReady = LibraryParsingHelpers.GetBoolProperty(entry, "readyForPickup", "isReady", "availableForPickup", "isReadyForPickup");
            var canGetIt = HasAllowedAction(entry, "getIt");
            var isFrozen = LibraryParsingHelpers.GetBoolProperty(entry, "frozen", "isFrozen", "suspended") ?? false;

            var status = isFrozen ? HoldStatus.Suspended : ParseHoldStatus(statusRaw, isReady, canGetIt);

            var holdResourceId = GetFlexibleId(meta, "id") ?? catalogId;
            var holdEntityType = LibraryParsingHelpers.GetStringProperty(meta, "type", "entityType")
                ?? LibraryParsingHelpers.GetStringProperty(entry, "entityType")
                ?? "FormatGroup";

            results.Add(new RemoteHoldItem(
                ExternalHoldId: holdId,
                ExternalCatalogId: catalogId,
                Title: title,
                Author: author,
                MediaType: LibraryParsingHelpers.InferMediaType(format),
                CoverImageUrl: LibraryParsingHelpers.GetStringProperty(entry, "coverImageUrl", "coverUrl")
                    ?? LibraryParsingHelpers.GetStringProperty(meta, "coverImageUrl", "coverUrl"),
                CatalogUrl: LibraryParsingHelpers.GetStringProperty(entry, "catalogUrl", "recordUrl")
                    ?? $"{baseUrl}/search/card?id={Uri.EscapeDataString(holdResourceId)}&entityType={Uri.EscapeDataString(holdEntityType)}",
                Status: status,
                StatusText: statusRaw,
                PickupLocation: pickupLocation,
                PickupByDate: pickupBy,
                QueuePosition: queuePosition,
                PlacedOn: placedOn));
        }

        return results;
    }

    public static RemoteAccountProfile ParseVegaProfileJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var patron = GetNestedObject(root, "patron", "profile", "user") ?? root;

        var homeLibrary = LibraryParsingHelpers.GetStringProperty(patron, "homeLibrary", "homeBranch", "branch", "homeLibraryName")
            ?? GetNestedString(patron, "homeLibrary", "name", "displayName", "label")
            ?? LibraryParsingHelpers.GetStringProperty(root, "homeLibrary", "homeBranch", "homeLibraryName");

        var expiresOn = LibraryParsingHelpers.TryParseLibraryDate(
            LibraryParsingHelpers.GetStringProperty(patron, "expirationDate", "cardExpirationDate", "expiresOn", "expiryDate")
            ?? LibraryParsingHelpers.GetStringProperty(root, "expirationDate", "cardExpirationDate", "expiresOn"));

        var fines = TryExtractDecimal(patron, "finesBalance", "fines", "moneyOwed", "totalFines", "balance")
            ?? TryExtractDecimal(root, "finesBalance", "fines", "moneyOwed", "totalFines", "balance");

        return new RemoteAccountProfile(homeLibrary, expiresOn, fines);
    }

    public sealed record FormatGroupMetadata(
        string? Author,
        string? Isbn,
        string? CallNumber,
        string? Publisher,
        int? PublicationYear,
        string? CoverImageUrl,
        MediaType? MediaType);

    private async Task<(IReadOnlyList<RemoteCheckoutItem> Checkouts, IReadOnlyList<RemoteHoldItem>? Holds)>
        EnrichWithCatalogMetadataAsync(
            HttpClient apiHttp,
            IReadOnlyList<RemoteCheckoutItem> checkouts,
            IReadOnlyList<RemoteHoldItem>? holds,
            CancellationToken cancellationToken)
    {
        HashSet<string> resourceIdsToFetch = [with(StringComparer.OrdinalIgnoreCase)];

        foreach (var item in checkouts)
        {
            if ((string.IsNullOrWhiteSpace(item.Author) || string.IsNullOrWhiteSpace(item.Isbn)) &&
                TryExtractFormatGroupId(item.CatalogUrl) is { } id)
            {
                resourceIdsToFetch.Add(id);
            }
        }

        if (holds is not null)
        {
            foreach (var hold in holds)
            {
                if (string.IsNullOrWhiteSpace(hold.Author) &&
                    TryExtractFormatGroupId(hold.CatalogUrl) is { } id)
                {
                    resourceIdsToFetch.Add(id);
                }
            }
        }

        if (resourceIdsToFetch.Count == 0)
        {
            return (checkouts, holds);
        }

        var metadataById = new ConcurrentDictionary<string, FormatGroupMetadata>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(6);

        var tasks = resourceIdsToFetch.Select(async resourceId =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                using var req = CreateVegaRequest(
                    HttpMethod.Get,
                    $"/api/search-result/search/format-groups/{Uri.EscapeDataString(resourceId)}",
                    "2");
                using var resp = await apiHttp.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return;
                }

                var json = await resp.Content.ReadAsStringAsync(cancellationToken);
                var parsed = ParseFormatGroupMetadataJson(json);
                if (parsed is not null)
                {
                    metadataById[resourceId] = parsed;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "FormatGroup metadata lookup skipped for {ResourceId}.", resourceId);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);

        if (metadataById.IsEmpty)
        {
            return (checkouts, holds);
        }

        List<RemoteCheckoutItem> enrichedCheckouts = [with(capacity: checkouts.Count)];
        foreach (var item in checkouts)
        {
            if (TryExtractFormatGroupId(item.CatalogUrl) is { } id &&
                metadataById.TryGetValue(id, out var meta))
            {
                enrichedCheckouts.Add(item with
                {
                    Author = item.Author ?? meta.Author,
                    Isbn = item.Isbn ?? meta.Isbn,
                    CallNumber = item.CallNumber ?? meta.CallNumber,
                    Publisher = item.Publisher ?? meta.Publisher,
                    PublicationYear = item.PublicationYear ?? meta.PublicationYear,
                    CoverImageUrl = item.CoverImageUrl ?? meta.CoverImageUrl,
                    MediaType = item.MediaType == MediaType.Other && meta.MediaType is { } mt ? mt : item.MediaType
                });
            }
            else
            {
                enrichedCheckouts.Add(item);
            }
        }

        IReadOnlyList<RemoteHoldItem>? enrichedHolds = holds;
        if (holds is not null)
        {
            List<RemoteHoldItem> updatedHolds = [with(capacity: holds.Count)];
            foreach (var hold in holds)
            {
                if (TryExtractFormatGroupId(hold.CatalogUrl) is { } id &&
                    metadataById.TryGetValue(id, out var meta))
                {
                    updatedHolds.Add(hold with
                    {
                        Author = hold.Author ?? meta.Author,
                        CoverImageUrl = hold.CoverImageUrl ?? meta.CoverImageUrl
                    });
                }
                else
                {
                    updatedHolds.Add(hold);
                }
            }

            enrichedHolds = updatedHolds;
        }

        return (enrichedCheckouts, enrichedHolds);
    }

    public static FormatGroupMetadata? ParseFormatGroupMetadataJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var rawAuthor = GetNestedString(root, "primaryAgent", "label", "name")
            ?? LibraryParsingHelpers.GetStringProperty(root, "author", "primaryAuthor");
        var author = rawAuthor is not null ? CleanAuthorLabel(rawAuthor) : null;

        var coverUrl = GetNestedString(root, "coverUrl", "medium", "small", "large")
            ?? LibraryParsingHelpers.GetStringProperty(root, "coverUrl", "coverImageUrl");

        string? isbn = null;
        string? callNumber = null;
        string? publisher = null;
        int? publicationYear = TryExtractYear(LibraryParsingHelpers.GetStringProperty(root, "publicationDate", "year"));
        MediaType? mediaType = null;

        if (root.TryGetProperty("materialTabs", out var tabs) && tabs.ValueKind == JsonValueKind.Array)
        {
            foreach (var tab in tabs.EnumerateArray())
            {
                if (mediaType is null)
                {
                    var tabName = LibraryParsingHelpers.GetStringProperty(tab, "name", "translationKey");
                    if (!string.IsNullOrWhiteSpace(tabName))
                    {
                        mediaType = LibraryParsingHelpers.InferMediaType(tabName);
                    }
                }

                if (isbn is null &&
                    tab.TryGetProperty("identifiedBy", out var idBy) &&
                    idBy.ValueKind == JsonValueKind.Object &&
                    idBy.TryGetProperty("isbn", out var isbns) &&
                    isbns.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in isbns.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.String)
                        {
                            continue;
                        }

                        var candidate = entry.GetString()?.Trim();
                        if (string.IsNullOrWhiteSpace(candidate))
                        {
                            continue;
                        }

                        // Prefer 13-digit ISBN if present, otherwise keep the first ISBN
                        if (candidate.Length == 13)
                        {
                            isbn = candidate;
                            break;
                        }

                        isbn ??= candidate;
                    }
                }

                if (tab.TryGetProperty("editions", out var editions) && editions.ValueKind == JsonValueKind.Array)
                {
                    foreach (var edition in editions.EnumerateArray())
                    {
                        callNumber ??= LibraryParsingHelpers.GetStringProperty(edition, "callNumber");
                        publisher ??= LibraryParsingHelpers.GetStringProperty(edition, "publisher");
                        publicationYear ??= TryExtractYear(LibraryParsingHelpers.GetStringProperty(edition, "publicationDate"));
                        coverUrl ??= GetNestedString(edition, "coverUrl", "medium", "small", "large");
                    }
                }
            }
        }

        return new FormatGroupMetadata(author, isbn, callNumber, publisher, publicationYear, coverUrl, mediaType);
    }

    private static string? TryExtractFormatGroupId(string? catalogUrl)
    {
        if (string.IsNullOrWhiteSpace(catalogUrl) || !Uri.TryCreate(catalogUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var entityType = ExtractQueryOrFragmentParam(uri, "entityType");
        if (!string.IsNullOrWhiteSpace(entityType) &&
            !string.Equals(entityType, "FormatGroup", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var id = ExtractQueryOrFragmentParam(uri, "id");
        return !string.IsNullOrWhiteSpace(id) && Guid.TryParse(id, out _) ? id : null;
    }

    private static string CleanAuthorLabel(string raw)
    {
        // Strip MARC authority birth/death year suffixes such as ", 1952-2001" or ", 1975-"
        var cleaned = Regex.Replace(raw.Trim(), @",\s*\d{4}\s*-\s*\d{0,4}\.?$", string.Empty);
        return cleaned.Trim().TrimEnd(',', '.');
    }

    private static int? TryExtractYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var match = Regex.Match(raw, @"\b(1[89]\d{2}|20\d{2})\b");
        return match.Success && int.TryParse(match.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year)
            ? year
            : null;
    }

    public static decimal? ParseVegaFinesTotalJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Object)
        {
            var direct = TryExtractDecimal(root, "total", "totalAmount", "balance", "amountOwed", "finesBalance");
            if (direct is not null)
            {
                return direct;
            }
        }

        if (TryGetJsonArray(root, out var items, "fines", "items", "data"))
        {
            var sum = 0m;
            foreach (var entry in items.EnumerateArray())
            {
                sum += TryExtractDecimal(entry, "amount", "balance", "itemCharge", "remainingAmount") ?? 0m;
            }

            return sum;
        }

        return null;
    }

    public static LibraryRenewResult ParseRenewalResponseJson(string payload, bool isHttpSuccess)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return new LibraryClientError("Library returned an empty renewal response.");
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            var succeeded = LibraryParsingHelpers.GetBoolProperty(root, "success", "renewed") ?? isHttpSuccess;
            var message = LibraryParsingHelpers.GetStringProperty(root, "message", "reason", "error", "errorMessage")
                ?? (succeeded ? "Item renewed successfully." : "Renewal rejected by library.");

            if (succeeded)
            {
                var newDue = LibraryParsingHelpers.TryParseLibraryDate(
                    LibraryParsingHelpers.GetStringProperty(root, "newDueDate", "dueDate", "dateDue"));
                var renewals = LibraryParsingHelpers.GetIntProperty(root, "renewalCount", "numberOfRenewals", "renewalsUsed");

                if (newDue is { } due)
                {
                    return new LibraryItemRenewed(due, renewals, message);
                }
            }

            var hasHolds = LibraryParsingHelpers.GetBoolProperty(root, "hasHolds", "blockedByHold")
                ?? LibraryParsingHelpers.IndicatesHoldByOthers(message);
            var isPastDue = message.Contains("overdue", StringComparison.OrdinalIgnoreCase) ||
                            message.Contains("past due", StringComparison.OrdinalIgnoreCase);
            var maxRenewals = message.Contains("maximum", StringComparison.OrdinalIgnoreCase) ||
                              message.Contains("limit", StringComparison.OrdinalIgnoreCase);

            return new LibraryRenewalRejected(hasHolds, isPastDue, maxRenewals, message);
        }
        catch (JsonException)
        {
            return new LibraryClientError("Unexpected response format from library during renewal.");
        }
    }

    private static HoldStatus ParseHoldStatus(string? raw, bool? isReady, bool canGetIt = false)
    {
        if (isReady == true || canGetIt)
        {
            return HoldStatus.ReadyForPickup;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return HoldStatus.Pending;
        }

        var trimmed = raw.Trim();

        // Vega Discover / III Sierra wire codes:
        // "b" = BibReadyToPickUp, "i" = ItemReadyToPickUp, "j" = VolumeReadyToPickUp, "r" = OverdriveItemReadyToBorrow
        if (trimmed.Contains("ready", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("pickup", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("pick up", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("available", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("hold shelf", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "ItemReadyToPickUp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "BibReadyToPickUp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "VolumeReadyToPickUp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "OverdriveItemReadyToBorrow", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "b", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "i", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "j", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "r", StringComparison.OrdinalIgnoreCase))
        {
            return HoldStatus.ReadyForPickup;
        }

        if (trimmed.Contains("transit", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("mail", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "ItemSentByMail", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "t", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "s", StringComparison.OrdinalIgnoreCase))
        {
            return HoldStatus.InTransit;
        }

        if (trimmed.Contains("suspend", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("pause", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("frozen", StringComparison.OrdinalIgnoreCase))
        {
            return HoldStatus.Suspended;
        }

        if (trimmed.Contains("cancel", StringComparison.OrdinalIgnoreCase))
        {
            return HoldStatus.Cancelled;
        }

        return HoldStatus.Pending;
    }

    private static bool HasAllowedAction(JsonElement entry, string actionName)
    {
        if (entry.ValueKind != JsonValueKind.Object ||
            !entry.TryGetProperty("allowedActions", out var actions) ||
            actions.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in actions.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String &&
                string.Equals(item.GetString(), actionName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static JsonElement? GetNestedObject(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Object)
            {
                return prop;
            }
        }

        return null;
    }

    private static string? GetNestedString(JsonElement element, string objectName, params string[] fieldNames)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(objectName, out var obj) &&
            obj.ValueKind == JsonValueKind.Object)
        {
            return LibraryParsingHelpers.GetStringProperty(obj, fieldNames);
        }

        return null;
    }

    private static string? GetFlexibleId(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.String)
            {
                var str = prop.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    return str.Trim();
                }
            }
            else if (prop.ValueKind == JsonValueKind.Number)
            {
                return prop.GetRawText();
            }
        }

        return null;
    }

    private static decimal? TryExtractDecimal(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var dec))
            {
                return dec;
            }

            if (prop.ValueKind == JsonValueKind.String)
            {
                var cleaned = prop.GetString()?.Replace("$", string.Empty, StringComparison.Ordinal).Trim();
                if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    private static bool TryGetJsonArray(JsonElement root, out JsonElement array, params string[] propertyNames)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in propertyNames)
            {
                if (root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Array)
                {
                    array = prop;
                    return true;
                }
            }
        }

        array = default;
        return false;
    }

    private static string? FindFieldName(IHtmlFormElement form, string[] candidateNames)
    {
        var inputs = form.QuerySelectorAll("input").OfType<IHtmlInputElement>().ToList();
        foreach (var candidate in candidateNames)
        {
            var match = inputs.FirstOrDefault(i =>
                string.Equals(i.Name, candidate, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match.Name;
            }
        }

        return null;
    }

    private static bool LooksLikeCasLoginPage(Uri uri, string html) =>
        uri.AbsolutePath.Contains("/iii/cas/login", StringComparison.OrdinalIgnoreCase) ||
        html.Contains("Login to My Account", StringComparison.OrdinalIgnoreCase) ||
        (html.Contains("name=\"code\"", StringComparison.OrdinalIgnoreCase) &&
         html.Contains("name=\"pin\"", StringComparison.OrdinalIgnoreCase));

    private static bool IsCasAuthFailure(Uri finalUri, string body) =>
        finalUri.AbsolutePath.Contains("/iii/cas/login", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("information you submitted was invalid", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase);

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static string? ExtractQueryOrFragmentParam(Uri uri, string key)
    {
        foreach (var part in new[] { uri.Query, uri.Fragment })
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            var trimmed = part.TrimStart('?', '#');
            foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0)
                {
                    continue;
                }

                var k = Uri.UnescapeDataString(pair[..eq]);
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair[(eq + 1)..]);
                }
            }
        }

        return null;
    }

    private static string CreateUrlSafeToken(int byteLength) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteLength))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string ComputeS256Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static SocketsHttpHandler CreateManualRedirectHandler() => new()
    {
        CookieContainer = new CookieContainer(),
        UseCookies = true,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    };

    private static SocketsHttpHandler CreateApiHandler() => new()
    {
        UseCookies = false,
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All
    };

    private static HttpClient CreateHttpClient(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; BookLook/1.0; +https://globalaudience.ca/book-look)");
        return http;
    }

    private HttpRequestMessage CreateVegaRequest(HttpMethod method, string relativePath, string apiVersion)
    {
        var req = new HttpRequestMessage(method, new Uri($"{VegaApiBaseUrl}{relativePath}"));
        req.Headers.TryAddWithoutValidation("api-version", apiVersion);
        return req;
    }

    private static HttpClient CreateVegaApiClient(HttpMessageHandler handler, string accessToken, string customerDomain)
    {
        var http = CreateHttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.TryAddWithoutValidation("iii-customer-domain", customerDomain);
        http.DefaultRequestHeaders.TryAddWithoutValidation("iii-host-domain", customerDomain);
        return http;
    }
}
