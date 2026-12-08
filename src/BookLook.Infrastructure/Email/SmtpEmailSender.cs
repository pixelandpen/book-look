using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Email;

/// <summary>
/// Standard SMTP email sender compatible with local <strong>Mailpit</strong> (<c>localhost:1025</c> or <c>mailpit:1025</c>)
/// as well as authenticated STARTTLS relays (Resend SMTP, Postmark, Amazon SES, Fastmail, etc.).
/// </summary>
public sealed class SmtpEmailSender(
    IOptions<BookLookOptions> options,
    ILogger<SmtpEmailSender> logger) : IEmailSender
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
        if (string.IsNullOrWhiteSpace(opts.SmtpHost))
        {
            throw new InvalidOperationException("SMTP_HOST must be configured when using SmtpEmailSender.");
        }

        using var message = new MailMessage
        {
            From = new MailAddress(opts.EmailFrom),
            Subject = content.Subject,
            Body = content.PlainText,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(toEmail));

        if (!string.IsNullOrWhiteSpace(opts.EmailReplyTo))
        {
            message.ReplyToList.Add(new MailAddress(opts.EmailReplyTo.Trim()));
        }

        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(content.PlainText, Encoding.UTF8, MediaTypeNames.Text.Plain));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(content.Html, Encoding.UTF8, MediaTypeNames.Text.Html));

        using var client = new SmtpClient(opts.SmtpHost.Trim(), opts.SmtpPort)
        {
            EnableSsl = opts.SmtpUseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };

        if (!string.IsNullOrWhiteSpace(opts.SmtpUsername))
        {
            client.Credentials = new NetworkCredential(opts.SmtpUsername.Trim(), opts.SmtpPassword ?? string.Empty);
        }

        await client.SendMailAsync(message, cancellationToken);
        logger.LogInformation("Dispatched {EmailType} email via SMTP host {SmtpHost}:{SmtpPort}.", emailType, opts.SmtpHost, opts.SmtpPort);
    }
}
