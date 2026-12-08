using BookLook.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace BookLook.Infrastructure.Email;

/// <summary>
/// Local development email sender that logs verification and family invitation tokens
/// to the console so full SaaS flows can be tested locally without configuring SMTP/SES/Resend.
/// </summary>
public sealed class DevConsoleEmailSender(ILogger<DevConsoleEmailSender> logger) : IEmailSender
{
    public Task SendEmailVerificationAsync(
        string toEmail,
        string displayName,
        string verificationToken,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "[DEV EMAIL] Verify email for {DisplayName} ({Email}) — token: {Token}",
            displayName,
            toEmail,
            verificationToken);

        return Task.CompletedTask;
    }

    public Task SendFamilyInvitationAsync(
        string toEmail,
        string familyName,
        string inviterName,
        string inviteToken,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "[DEV EMAIL] {InviterName} invited {Email} to join family '{FamilyName}' — invite token: {Token}",
            inviterName,
            toEmail,
            familyName,
            inviteToken);

        return Task.CompletedTask;
    }
}
