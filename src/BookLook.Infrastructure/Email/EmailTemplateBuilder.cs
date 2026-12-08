using System.Net;

namespace BookLook.Infrastructure.Email;

public sealed record EmailContent(string Subject, string PlainText, string Html);

/// <summary>
/// Builds clean, responsive HTML and plain-text transactional emails for Book Look
/// (verification, family invitations, and password resets).
/// </summary>
public static class EmailTemplateBuilder
{
    public static string BuildActionUrl(string publicBaseUrl, string queryParam, string token)
    {
        var normalizedBase = string.IsNullOrWhiteSpace(publicBaseUrl)
            ? "http://localhost:5085"
            : publicBaseUrl.TrimEnd('/');

        return $"{normalizedBase}/?{queryParam}={Uri.EscapeDataString(token)}";
    }

    public static EmailContent BuildEmailVerification(string appName, string publicBaseUrl, string displayName, string token)
    {
        var url = BuildActionUrl(publicBaseUrl, "verify", token);
        var subject = $"Verify your {appName} email address";
        var text = $"""
            Hi {displayName},

            Welcome to {appName}! Please verify your email address by opening the link below:

            {url}

            This link expires in 24 hours. If you did not create a {appName} account, you can safely ignore this message.
            """;

        var html = WrapHtml(
            appName,
            "Verify your email address",
            $"Hi {Encode(displayName)}, welcome to {Encode(appName)}! Click the button below to confirm your email address.",
            "Verify Email Address",
            url,
            "This link expires in 24 hours. If you didn't create this account, you can safely ignore this email.");

        return new EmailContent(subject, text, html);
    }

    public static EmailContent BuildFamilyInvitation(
        string appName,
        string publicBaseUrl,
        string familyName,
        string inviterName,
        string token)
    {
        var url = BuildActionUrl(publicBaseUrl, "invite", token);
        var subject = $"{inviterName} invited you to join {familyName} on {appName}";
        var text = $"""
            Hi there,

            {inviterName} invited you to join the "{familyName}" family workspace on {appName} to share Kitchener & Waterloo Public Library due dates, holds, renewals, and ratings.

            Accept your invitation and create your personal login here:

            {url}

            If you weren't expecting this invitation, you can safely ignore this message.
            """;

        var html = WrapHtml(
            appName,
            $"Join {Encode(familyName)}",
            $"{Encode(inviterName)} invited you to join the <strong>{Encode(familyName)}</strong> workspace on {Encode(appName)} so you can share library checkouts, holds, renewals, and reading ratings.",
            "Accept Family Invitation",
            url,
            "Register with the exact email address that received this invite. If you weren't expecting this invitation, you can ignore this email.");

        return new EmailContent(subject, text, html);
    }

    public static EmailContent BuildPasswordReset(string appName, string publicBaseUrl, string displayName, string token)
    {
        var url = BuildActionUrl(publicBaseUrl, "reset", token);
        var subject = $"Reset your {appName} password";
        var text = $"""
            Hi {displayName},

            We received a request to reset your {appName} password. Open the link below to choose a new password:

            {url}

            This link expires in 1 hour and can only be used once. If you did not request a password reset, you can safely ignore this email—your password has not changed.
            """;

        var html = WrapHtml(
            appName,
            "Reset your password",
            $"Hi {Encode(displayName)}, we received a request to reset your {Encode(appName)} password. Click below to choose a new password.",
            "Reset Password",
            url,
            "This single-use link expires in 1 hour. If you didn't request a reset, ignore this message—your account remains secure.");

        return new EmailContent(subject, text, html);
    }

    private static string WrapHtml(
        string appName,
        string heading,
        string bodyHtml,
        string buttonLabel,
        string actionUrl,
        string footerText)
    {
        var encodedApp = Encode(appName);
        var encodedUrl = Encode(actionUrl);

        return $$"""
            <!doctype html>
            <html lang="en">
            <body style="margin:0;padding:24px;background:#FAF8F4;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;color:#1C2420;">
              <div style="max-width:520px;margin:0 auto;background:#FFFFFF;border:1px solid #E4DFD5;border-radius:16px;padding:28px;">
                <div style="display:inline-block;background:#1B4D3E;color:#FFFFFF;font-weight:800;padding:8px 12px;border-radius:10px;font-size:14px;margin-bottom:16px;">{{encodedApp}}</div>
                <h1 style="margin:0 0 12px;font-size:20px;line-height:1.3;">{{heading}}</h1>
                <p style="margin:0 0 20px;font-size:15px;line-height:1.5;color:#33413B;">{{bodyHtml}}</p>
                <p style="margin:0 0 22px;">
                  <a href="{{encodedUrl}}" style="display:inline-block;background:#1B4D3E;color:#FFFFFF;text-decoration:none;font-weight:600;padding:12px 20px;border-radius:10px;font-size:15px;">{{Encode(buttonLabel)}}</a>
                </p>
                <p style="margin:0 0 14px;font-size:12px;color:#5A6560;word-break:break-all;">Or copy and paste this link:<br />{{encodedUrl}}</p>
                <hr style="border:none;border-top:1px solid #E4DFD5;margin:18px 0;" />
                <p style="margin:0;font-size:12px;color:#5A6560;line-height:1.45;">{{Encode(footerText)}}</p>
              </div>
            </body>
            </html>
            """;
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
