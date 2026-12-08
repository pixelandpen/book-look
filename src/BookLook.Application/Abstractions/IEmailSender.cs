namespace BookLook.Application.Abstractions;

/// <summary>
/// Outbound transactional email abstraction for email verification and family invitations.
/// Replace the local console/dev implementation with Postmark, Resend, or Amazon SES in production.
/// </summary>
public interface IEmailSender
{
    Task SendEmailVerificationAsync(
        string toEmail,
        string displayName,
        string verificationToken,
        CancellationToken cancellationToken = default);

    Task SendFamilyInvitationAsync(
        string toEmail,
        string familyName,
        string inviterName,
        string inviteToken,
        CancellationToken cancellationToken = default);

    Task SendPasswordResetAsync(
        string toEmail,
        string displayName,
        string resetToken,
        CancellationToken cancellationToken = default);
}
