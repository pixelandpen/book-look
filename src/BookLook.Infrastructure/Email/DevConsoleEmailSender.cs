using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Email;

/// <summary>
/// Local development email sender that logs clickable verification, invitation, and password-reset URLs
/// to the console so full SaaS flows can be tested locally without configuring Resend or Mailpit.
/// </summary>
public sealed class DevConsoleEmailSender(
    IOptions<BookLookOptions> options,
    ILogger<DevConsoleEmailSender> logger) : IEmailSender
{
    public Task SendEmailVerificationAsync(
        string toEmail,
        string displayName,
        string verificationToken,
        CancellationToken cancellationToken = default)
    {
        var url = EmailTemplateBuilder.BuildActionUrl(options.Value.PublicBaseUrl, "verify", verificationToken);
        logger.LogInformation(
            "[DEV EMAIL] Verify email for {DisplayName} ({Email}) — {Url}",
            displayName,
            toEmail,
            url);

        return Task.CompletedTask;
    }

    public Task SendFamilyInvitationAsync(
        string toEmail,
        string familyName,
        string inviterName,
        string inviteToken,
        CancellationToken cancellationToken = default)
    {
        var url = EmailTemplateBuilder.BuildActionUrl(options.Value.PublicBaseUrl, "invite", inviteToken);
        logger.LogInformation(
            "[DEV EMAIL] {InviterName} invited {Email} to join family '{FamilyName}' — {Url}",
            inviterName,
            toEmail,
            familyName,
            url);

        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(
        string toEmail,
        string displayName,
        string resetToken,
        CancellationToken cancellationToken = default)
    {
        var url = EmailTemplateBuilder.BuildActionUrl(options.Value.PublicBaseUrl, "reset", resetToken);
        logger.LogInformation(
            "[DEV EMAIL] Password reset for {DisplayName} ({Email}) — {Url}",
            displayName,
            toEmail,
            url);

        return Task.CompletedTask;
    }
}
