using BookLook.Domain.Enums;

namespace BookLook.Domain.Entities;

/// <summary>
/// Authenticated user account (email + password + optional TOTP MFA) belonging to a single <see cref="Family"/>.
/// </summary>
public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid FamilyId { get; set; }

    public Family Family { get; set; } = null!;

    public required string Email { get; set; }

    public required string NormalizedEmail { get; set; }

    public required string DisplayName { get; set; }

    public FamilyRole Role { get; set; } = FamilyRole.Member;

    /// <summary>PBKDF2-HMAC-SHA512 password hash envelope.</summary>
    public required string PasswordHash { get; set; }

    /// <summary>Rotated on password change, MFA toggle, or session revocation to immediately invalidate old cookies.</summary>
    public required string SecurityStamp { get; set; }

    public bool EmailVerified { get; set; }

    public string? EmailVerificationTokenHash { get; set; }

    public DateTimeOffset? EmailVerificationExpiresAt { get; set; }

    public string? PasswordResetTokenHash { get; set; }

    public DateTimeOffset? PasswordResetExpiresAt { get; set; }

    public bool MfaEnabled { get; set; }

    /// <summary>AES-256-GCM encrypted Base32 TOTP secret (bound to user ID via AEAD).</summary>
    public string? EncryptedTotpSecret { get; set; }

    /// <summary>AES-256-GCM encrypted TOTP secret awaiting first 6-digit confirmation before MFA activates.</summary>
    public string? PendingEncryptedTotpSecret { get; set; }

    /// <summary>Prevents replay of the same 30-second TOTP code within its validity window.</summary>
    public long? LastUsedTotpStep { get; set; }

    public int FailedLoginCount { get; set; }

    public DateTimeOffset? LockoutEndsAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }

    public ICollection<MfaRecoveryCode> RecoveryCodes { get; } = [];
}
