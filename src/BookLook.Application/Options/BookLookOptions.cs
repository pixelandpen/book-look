namespace BookLook.Application.Options;

public sealed class BookLookOptions
{
    public const string SectionName = "BookLook";

    public string AppName { get; set; } = "Book Look";

    public int AlmostDueThresholdDays { get; set; } = 3;

    public int SyncIntervalMinutes { get; set; } = 60;

    public bool UseDemoProviders { get; set; }

    public string? PathBase { get; set; }

    public string KplBaseUrl { get; set; } = "https://kpl-kitch.ca.iiivega.com";

    public string WplBaseUrl { get; set; } = "https://wpl-kitch.ca.iiivega.com";

    public string VegaApiBaseUrl { get; set; } = "https://ca.iiivega.com";

    public string KeycloakRealmBaseUrl { get; set; } = "https://auth.ca.iiivega.com/auth/realms/kitch";

    public string KeycloakClientId { get; set; } = "convergence";

    public string CasLoginUrl { get; set; } = "https://books.kpl.org/iii/cas/login";

    /// <summary>
    /// Redis TTL for the tenant- and date-scoped dashboard cache (default 24 hours; invalidated immediately on sync/mutations).
    /// </summary>
    public int DashboardCacheSeconds { get; set; } = 86_400;

    /// <summary>Maximum consecutive failed password or MFA attempts before temporary account lockout.</summary>
    public int MaxFailedLoginAttempts { get; set; } = 5;

    /// <summary>Duration of temporary account lockout after repeated failed attempts.</summary>
    public int LockoutMinutes { get; set; } = 15;

    /// <summary>How long family invitation links remain valid.</summary>
    public int InvitationExpiryDays { get; set; } = 7;

    /// <summary>
    /// When true, blocks full sign-in until the user verifies their email address via the verification link.
    /// Defaults to false for easy local testing without an SMTP server; enable in production with a transactional email provider.
    /// </summary>
    public bool RequireEmailVerification { get; set; }
}
