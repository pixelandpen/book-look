using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Email;

/// <summary>
/// Production transactional email sender using the Resend HTTPS API (<c>POST /emails</c>).
/// Works over standard port 443 (never blocked by VPS SMTP firewalls) and supports <c>Reply-To</c>
/// forwarding to a personal inbox without requiring hosted mailboxes on your custom domain.
/// </summary>
public sealed class ResendEmailSender(
    HttpClient httpClient,
    IOptions<BookLookOptions> options,
    ILogger<ResendEmailSender> logger) : IEmailSender
{
    public Task SendEmailVerificationAsync(
        string toEmail,
        string displayName,
        string verificationToken,
        CancellationToken cancellationToken = default)
    {
        var opts = options.Value;
        var content = EmailTemplateBuilder.BuildEmailVerification(opts.AppName, opts.PublicBaseUrl, displayName, verificationToken);
        return SendAsync(toEmail, content, "email_verification", cancellationToken);
    }

    public Task SendFamilyInvitationAsync(
        string toEmail,
        string familyName,
        string inviterName,
        string inviteToken,
        CancellationToken cancellationToken = default)
    {
        var opts = options.Value;
        var content = EmailTemplateBuilder.BuildFamilyInvitation(opts.AppName, opts.PublicBaseUrl, familyName, inviterName, inviteToken);
        return SendAsync(toEmail, content, "family_invitation", cancellationToken);
    }

    public Task SendPasswordResetAsync(
        string toEmail,
        string displayName,
        string resetToken,
        CancellationToken cancellationToken = default)
    {
        var opts = options.Value;
        var content = EmailTemplateBuilder.BuildPasswordReset(opts.AppName, opts.PublicBaseUrl, displayName, resetToken);
        return SendAsync(toEmail, content, "password_reset", cancellationToken);
    }

    private async Task SendAsync(
        string toEmail,
        EmailContent content,
        string emailType,
        CancellationToken cancellationToken)
    {
        var opts = options.Value;
        var apiKey = opts.ResendApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("RESEND_API_KEY must be configured when using ResendEmailSender.");
        }

        var endpoint = $"{opts.ResendApiBaseUrl.TrimEnd('/')}/emails";
        var payload = new ResendEmailPayload(
            From: opts.EmailFrom,
            To: [toEmail],
            ReplyTo: string.IsNullOrWhiteSpace(opts.EmailReplyTo) ? null : opts.EmailReplyTo.Trim(),
            Subject: content.Subject,
            Html: content.Html,
            Text: content.PlainText);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogError(
                "Resend API failed to send {EmailType} email (HTTP {StatusCode}): {ErrorBody}",
                emailType,
                (int)response.StatusCode,
                body.Length > 300 ? body[..300] : body);

            throw new InvalidOperationException($"Resend API returned HTTP {(int)response.StatusCode} while sending {emailType} email.");
        }

        logger.LogInformation("Dispatched {EmailType} email via Resend API.", emailType);
    }

    private sealed record ResendEmailPayload(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] string[] To,
        [property: JsonPropertyName("reply_to"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReplyTo,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("html")] string Html,
        [property: JsonPropertyName("text")] string Text);
}
