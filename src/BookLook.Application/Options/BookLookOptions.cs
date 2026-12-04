namespace BookLook.Application.Options;

public sealed class BookLookOptions
{
    public const string SectionName = "BookLook";

    public int AlmostDueThresholdDays { get; set; } = 3;

    public int SyncIntervalMinutes { get; set; } = 60;

    public bool UseDemoProviders { get; set; }

    public string? PathBase { get; set; }

    public string? HouseholdPassphrase { get; set; }

    public string KplBaseUrl { get; set; } = "https://kpl-kitch.ca.iiivega.com";

    public string WplBaseUrl { get; set; } = "https://wpl-kitch.ca.iiivega.com";

    public string VegaApiBaseUrl { get; set; } = "https://ca.iiivega.com";

    public string KeycloakRealmBaseUrl { get; set; } = "https://auth.ca.iiivega.com/auth/realms/kitch";

    public string KeycloakClientId { get; set; } = "convergence";

    public string CasLoginUrl { get; set; } = "https://books.kpl.org/iii/cas/login";

    /// <summary>
    /// Redis TTL for the date-scoped dashboard cache (default 24 hours; invalidated immediately on sync/mutations).
    /// </summary>
    public int DashboardCacheSeconds { get; set; } = 86_400;
}
