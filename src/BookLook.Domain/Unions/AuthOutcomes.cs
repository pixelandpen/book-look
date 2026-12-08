using BookLook.Domain.Enums;

namespace BookLook.Domain.Unions;

// --- Registration outcomes ---

public sealed record class RegistrationSucceeded(
    Guid UserId,
    Guid FamilyId,
    string FamilyName,
    string Email,
    string DisplayName,
    FamilyRole Role,
    bool EmailVerified,
    string? DevVerificationToken);

public sealed record class EmailAlreadyRegistered(string Email);

public sealed record class InvalidInvitation(string Message);

public sealed record class WeakPassword(string Message);

public union RegisterOutcome(
    RegistrationSucceeded,
    EmailAlreadyRegistered,
    InvalidInvitation,
    WeakPassword);

// --- Login outcomes ---

public sealed record class LoginAuthenticated(
    Guid UserId,
    Guid FamilyId,
    string FamilyName,
    string Email,
    string DisplayName,
    FamilyRole Role,
    string SecurityStamp,
    bool MfaEnabled,
    bool EmailVerified);

public sealed record class LoginMfaRequired(
    Guid UserId,
    string Email,
    string SecurityStamp);

public sealed record class InvalidCredentials(string Message);

public sealed record class AccountLockedOut(DateTimeOffset LockoutEndsAt, string Message);

public union LoginOutcome(
    LoginAuthenticated,
    LoginMfaRequired,
    InvalidCredentials,
    AccountLockedOut);

// --- MFA verification outcomes ---

public sealed record class MfaVerified(
    Guid UserId,
    Guid FamilyId,
    string FamilyName,
    string Email,
    string DisplayName,
    FamilyRole Role,
    string SecurityStamp,
    bool EmailVerified,
    bool UsedRecoveryCode,
    int RemainingRecoveryCodes);

public sealed record class InvalidMfaCode(string Message);

public sealed record class MfaChallengeInvalid(string Message);

public union MfaVerifyOutcome(
    MfaVerified,
    InvalidMfaCode,
    MfaChallengeInvalid,
    AccountLockedOut);

// --- MFA enrollment / management outcomes ---

public sealed record class MfaActivated(
    string SecurityStamp,
    IReadOnlyList<string> RecoveryCodes);

public sealed record class MfaNotPending(string Message);

public union MfaConfirmOutcome(
    MfaActivated,
    MfaNotPending,
    InvalidMfaCode);

public sealed record class MfaDisabled(string SecurityStamp);

public sealed record class MfaNotEnabled(string Message);

public union MfaDisableOutcome(
    MfaDisabled,
    InvalidCredentials,
    InvalidMfaCode,
    MfaNotEnabled);

public sealed record class RecoveryCodesRegenerated(IReadOnlyList<string> RecoveryCodes);

public union RegenerateRecoveryCodesOutcome(
    RecoveryCodesRegenerated,
    InvalidCredentials,
    InvalidMfaCode,
    MfaNotEnabled);

// --- Password change outcomes ---

public sealed record class PasswordChanged(string SecurityStamp);

public union PasswordChangeOutcome(
    PasswordChanged,
    InvalidCredentials,
    WeakPassword);

// --- Password reset outcomes ---

public sealed record class PasswordResetSucceeded(string Email);

public sealed record class PasswordResetTokenInvalid(string Message);

public union PasswordResetOutcome(
    PasswordResetSucceeded,
    PasswordResetTokenInvalid,
    WeakPassword);

// --- Email verification outcomes ---

public sealed record class EmailVerifiedSucceeded(string Email);

public sealed record class EmailVerificationInvalid(string Message);

public union VerifyEmailOutcome(
    EmailVerifiedSucceeded,
    EmailVerificationInvalid);

// --- Family invitation outcomes ---

public sealed record class InvitationCreated(
    Guid InvitationId,
    string Email,
    FamilyRole Role,
    DateTimeOffset ExpiresAt,
    string? DevInviteToken);

public sealed record class ForbiddenRole(string Message);

public union InvitationCreateOutcome(
    InvitationCreated,
    EmailAlreadyRegistered,
    ForbiddenRole);
