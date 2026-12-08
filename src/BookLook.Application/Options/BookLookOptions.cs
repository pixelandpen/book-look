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
    /// Defaults to false for easy local testing without an SMTP server; enable in production with Resend or SMTP.
    /// </summary>
    public bool RequireEmailVerification { get; set; }

    /// <summary>
    /// Public base URL (including PathBase, e.g. "https://globalaudience.ca/book-look" or "http://localhost:5085")
    /// used to construct clickable verification, invitation, and password-reset links in outbound emails.
    /// </summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5085";

    /// <summary>Outbound "From" header for transactional emails (e.g. "Book Look &lt;noreply@mail.globalaudience.ca&gt;").</summary>
    public string EmailFrom { get; set; } = "Book Look <noreply@booklook.local>";

    /// <summary>Optional "Reply-To" address (configured via BOOKLOOK_EMAIL_REPLY_TO in .env; never committed to Git).</summary>
    public string? EmailReplyTo { get; set; }

    /// <summary>Resend API key (RESEND_API_KEY). When set, outbound emails are sent via the Resend HTTPS API.</summary>
    public string? ResendApiKey { get; set; }

    /// <summary>Resend API base URL (defaults to https://api.resend.com).</summary>
    public string ResendApiBaseUrl { get; set; } = "https://api.resend.com";

    /// <summary>SMTP host (SMTP_HOST, e.g. "localhost" or "mailpit" for Mailpit). Used when RESEND_API_KEY is not set.</summary>
    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 1025;

    public string? SmtpUsername { get; set; }

    public string? SmtpPassword { get; set; }

    public bool SmtpUseSsl { get; set; }
}
