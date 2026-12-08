using System.ComponentModel.DataAnnotations;
using BookLook.Domain.Enums;

namespace BookLook.Application.Contracts;

public sealed class RegisterRequest
{
    [Required(ErrorMessage = "Email address is required.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254)]
    public required string Email { get; init; }

    [Required(ErrorMessage = "Password is required.")]
    [StringLength(128, MinimumLength = 12, ErrorMessage = "Password must be at least 12 characters long.")]
    public required string Password { get; init; }

    [Required(ErrorMessage = "Your name is required.")]
    [StringLength(80, MinimumLength = 1, ErrorMessage = "Name must be between 1 and 80 characters.")]
    public required string DisplayName { get; init; }

    [StringLength(100, ErrorMessage = "Family name cannot exceed 100 characters.")]
    public string? FamilyName { get; init; }

    [StringLength(128)]
    public string? InviteToken { get; init; }
}

public sealed class LoginRequest
{
    [Required(ErrorMessage = "Email address is required.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254)]
    public required string Email { get; init; }

    [Required(ErrorMessage = "Password is required.")]
    [StringLength(128, MinimumLength = 1)]
    public required string Password { get; init; }

    public bool RememberMe { get; init; } = true;
}

public sealed class VerifyMfaRequest
{
    [Required(ErrorMessage = "Verification code is required.")]
    [StringLength(32, MinimumLength = 6)]
    public required string Code { get; init; }

    public bool IsRecoveryCode { get; init; }

    public bool RememberMe { get; init; } = true;
}

public sealed class VerifyEmailRequest
{
    [Required(ErrorMessage = "Verification token is required.")]
    [StringLength(128, MinimumLength = 8)]
    public required string Token { get; init; }
}

public sealed class ConfirmMfaRequest
{
    [Required(ErrorMessage = "6-digit authenticator code is required.")]
    [StringLength(16, MinimumLength = 6)]
    public required string Code { get; init; }
}

public sealed class DisableMfaRequest
{
    [Required(ErrorMessage = "Current password is required.")]
    [StringLength(128, MinimumLength = 1)]
    public required string CurrentPassword { get; init; }

    [Required(ErrorMessage = "Authenticator or recovery code is required.")]
    [StringLength(32, MinimumLength = 6)]
    public required string Code { get; init; }

    public bool IsRecoveryCode { get; init; }
}

public sealed class RegenerateRecoveryCodesRequest
{
    [Required(ErrorMessage = "Current password is required.")]
    [StringLength(128, MinimumLength = 1)]
    public required string CurrentPassword { get; init; }

    [Required(ErrorMessage = "6-digit authenticator code is required.")]
    [StringLength(16, MinimumLength = 6)]
    public required string Code { get; init; }
}

public sealed class ChangePasswordRequest
{
    [Required(ErrorMessage = "Current password is required.")]
    [StringLength(128, MinimumLength = 1)]
    public required string CurrentPassword { get; init; }

    [Required(ErrorMessage = "New password is required.")]
    [StringLength(128, MinimumLength = 12, ErrorMessage = "New password must be at least 12 characters long.")]
    public required string NewPassword { get; init; }
}

public sealed class ForgotPasswordRequest
{
    [Required(ErrorMessage = "Email address is required.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254)]
    public required string Email { get; init; }
}

public sealed class ResetPasswordRequest
{
    [Required(ErrorMessage = "Password reset token is required.")]
    [StringLength(128, MinimumLength = 8)]
    public required string Token { get; init; }

    [Required(ErrorMessage = "New password is required.")]
    [StringLength(128, MinimumLength = 12, ErrorMessage = "New password must be at least 12 characters long.")]
    public required string NewPassword { get; init; }
}

public sealed class CreateInvitationRequest
{
    [Required(ErrorMessage = "Email address is required.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254)]
    public required string Email { get; init; }

    [EnumDataType(typeof(FamilyRole))]
    public FamilyRole Role { get; init; } = FamilyRole.Member;
}

public sealed class UpdateFamilySettingsRequest
{
    [Required(ErrorMessage = "Family name is required.")]
    [StringLength(100, MinimumLength = 1)]
    public required string FamilyName { get; init; }

    [Range(1, 14, ErrorMessage = "Almost-due threshold must be between 1 and 14 days.")]
    public int AlmostDueThresholdDays { get; init; } = 3;
}

public sealed class DeleteAccountRequest
{
    [Required(ErrorMessage = "Current password is required to confirm deletion.")]
    [StringLength(128, MinimumLength = 1)]
    public required string CurrentPassword { get; init; }

    public bool DeleteEntireFamily { get; init; }
}

public sealed record AuthenticatedUserDto(
    Guid UserId,
    Guid FamilyId,
    string FamilyName,
    string Email,
    string DisplayName,
    FamilyRole Role,
    bool EmailVerified,
    bool MfaEnabled);

public sealed record AuthStatusResponse(
    bool IsAuthenticated,
    bool MfaPending,
    string BasePath,
    AuthenticatedUserDto? User);

public sealed record MfaSetupResponse(
    string ManualEntryKey,
    string OtpAuthUri,
    string QrCodeSvg,
    string Issuer,
    string AccountEmail);

public sealed record FamilyUserDto(
    Guid UserId,
    string Email,
    string DisplayName,
    FamilyRole Role,
    bool EmailVerified,
    bool MfaEnabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt);

public sealed record PendingInvitationDto(
    Guid Id,
    string Email,
    FamilyRole Role,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

public sealed record SecurityAuditEventDto(
    Guid Id,
    string EventType,
    string? Detail,
    string? IpAddress,
    DateTimeOffset CreatedAt);

public sealed record AccountOverviewResponse(
    AuthenticatedUserDto CurrentUser,
    int AlmostDueThresholdDays,
    int UnusedRecoveryCodesCount,
    IReadOnlyList<FamilyUserDto> FamilyUsers,
    IReadOnlyList<PendingInvitationDto> PendingInvitations,
    IReadOnlyList<SecurityAuditEventDto> RecentAuditEvents);

public sealed record FamilyExportDto(
    DateTimeOffset ExportedAt,
    string FamilyName,
    int AlmostDueThresholdDays,
    IReadOnlyList<FamilyUserDto> Users,
    IReadOnlyList<MemberDto> LibraryCards,
    IReadOnlyList<CheckoutItemDto> Checkouts,
    IReadOnlyList<HoldItemDto> Holds,
    IReadOnlyList<SecurityAuditEventDto> AuditEvents);
