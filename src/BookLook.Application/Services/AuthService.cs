using System.Security.Cryptography;
using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using BookLook.Domain.Entities;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BookLook.Application.Services;

/// <summary>
/// Handles SaaS user registration, email verification, password login with lockout protection,
/// RFC 6238 TOTP MFA enrollment/verification, single-use recovery codes, and security audit logging.
/// </summary>
public sealed class AuthService(
    IBookLookDbContext dbContext,
    IPasswordHasher passwordHasher,
    ICredentialProtector credentialProtector,
    ITotpService totpService,
    IEmailSender emailSender,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options)
{
    private const string RecoveryCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int RecoveryCodeCount = 8;
    private const string DummyPasswordHashPlaceholder = "BookLook-Timing-Normalization-Passphrase-2026!";

    private string? _dummyPasswordHash;

    public async Task<RegisterOutcome> RegisterAsync(
        RegisterRequest request,
        string? ipAddress,
        bool exposeDevToken,
        CancellationToken cancellationToken = default)
    {
        var passwordError = ValidatePasswordStrength(request.Password);
        if (passwordError is not null)
        {
            return new WeakPassword(passwordError);
        }

        var email = request.Email.Trim();
        var normalizedEmail = NormalizeEmail(email);

        var emailExists = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (emailExists)
        {
            return new EmailAlreadyRegistered(email);
        }

        var now = timeProvider.GetUtcNow();
        Family family;
        FamilyRole assignedRole;
        FamilyInvitation? acceptedInvitation = null;

        if (!string.IsNullOrWhiteSpace(request.InviteToken))
        {
            var tokenHash = credentialProtector.ComputeTokenHash(request.InviteToken, "family-invite");
            acceptedInvitation = await dbContext.FamilyInvitations
                .IgnoreQueryFilters()
                .Include(i => i.Family)
                .FirstOrDefaultAsync(i => i.TokenHash == tokenHash, cancellationToken);

            if (acceptedInvitation is null ||
                acceptedInvitation.AcceptedAt is not null ||
                acceptedInvitation.ExpiresAt <= now)
            {
                return new InvalidInvitation("This family invitation link is invalid or has expired.");
            }

            if (!string.Equals(acceptedInvitation.NormalizedEmail, normalizedEmail, StringComparison.Ordinal))
            {
                return new InvalidInvitation("Please register using the exact email address the invitation was sent to.");
            }

            family = acceptedInvitation.Family;
            assignedRole = acceptedInvitation.Role;
            acceptedInvitation.AcceptedAt = now;
        }
        else
        {
            var familyName = string.IsNullOrWhiteSpace(request.FamilyName)
                ? $"{request.DisplayName.Trim()}'s Family"
                : request.FamilyName.Trim();

            family = new Family
            {
                Name = familyName,
                AlmostDueThresholdDays = options.Value.AlmostDueThresholdDays,
                CreatedAt = now
            };
            dbContext.Families.Add(family);
            assignedRole = FamilyRole.Owner;
        }

        var rawVerificationToken = GenerateUrlSafeToken(32);
        var verificationTokenHash = credentialProtector.ComputeTokenHash(rawVerificationToken, "email-verify");

        var user = new AppUser
        {
            FamilyId = family.Id,
            Family = family,
            Email = email,
            NormalizedEmail = normalizedEmail,
            DisplayName = request.DisplayName.Trim(),
            Role = assignedRole,
            PasswordHash = passwordHasher.HashPassword(request.Password),
            SecurityStamp = GenerateSecurityStamp(),
            EmailVerified = acceptedInvitation is not null, // Invited email proved receipt of the invite token
            EmailVerificationTokenHash = acceptedInvitation is null ? verificationTokenHash : null,
            EmailVerificationExpiresAt = acceptedInvitation is null ? now.AddHours(24) : null,
            MfaEnabled = false,
            CreatedAt = now,
            LastLoginAt = now
        };

        dbContext.Users.Add(user);
        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = family.Id,
            UserId = user.Id,
            EventType = acceptedInvitation is not null ? "user.registered_via_invite" : "family.registered",
            Detail = $"Account created for {email} ({assignedRole}).",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        if (!user.EmailVerified)
        {
            await emailSender.SendEmailVerificationAsync(user.Email, user.DisplayName, rawVerificationToken, cancellationToken);
        }

        return new RegistrationSucceeded(
            user.Id,
            family.Id,
            family.Name,
            user.Email,
            user.DisplayName,
            user.Role,
            user.EmailVerified,
            exposeDevToken && !user.EmailVerified ? rawVerificationToken : null);
    }

    public async Task<VerifyEmailOutcome> VerifyEmailAsync(
        string rawToken,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var tokenHash = credentialProtector.ComputeTokenHash(rawToken, "email-verify");

        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.EmailVerificationTokenHash == tokenHash, cancellationToken);

        if (user is null ||
            user.EmailVerificationExpiresAt is null ||
            user.EmailVerificationExpiresAt <= now)
        {
            return new EmailVerificationInvalid("This email verification token is invalid or has expired.");
        }

        user.EmailVerified = true;
        user.EmailVerificationTokenHash = null;
        user.EmailVerificationExpiresAt = null;

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "user.email_verified",
            Detail = $"Email verified for {user.Email}.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new EmailVerifiedSucceeded(user.Email);
    }

    public async Task<LoginOutcome> LoginAsync(
        LoginRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var normalizedEmail = NormalizeEmail(request.Email);

        var user = await dbContext.Users
            .Include(u => u.Family)
            .FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (user is null)
        {
            // Equalize PBKDF2 work even for unknown emails to mitigate timing-based account enumeration
            _dummyPasswordHash ??= passwordHasher.HashPassword(DummyPasswordHashPlaceholder);
            passwordHasher.VerifyPassword(request.Password, _dummyPasswordHash);
            return new InvalidCredentials("Invalid email address or password.");
        }

        if (user.LockoutEndsAt is { } lockoutUntil && lockoutUntil > now)
        {
            var minutesLeft = Math.Max(1, (int)Math.Ceiling((lockoutUntil - now).TotalMinutes));
            return new AccountLockedOut(
                lockoutUntil,
                $"Too many failed attempts. Please try again in {minutesLeft} {(minutesLeft == 1 ? "minute" : "minutes")}.");
        }

        if (!passwordHasher.VerifyPassword(request.Password, user.PasswordHash))
        {
            await RecordFailedAttemptAsync(user, "auth.login_failed", "Incorrect password.", ipAddress, now, cancellationToken);

            if (user.LockoutEndsAt is { } lockedUntil && lockedUntil > now)
            {
                return new AccountLockedOut(
                    lockedUntil,
                    $"Account temporarily locked for {options.Value.LockoutMinutes} minutes after repeated failed sign-in attempts.");
            }

            return new InvalidCredentials("Invalid email address or password.");
        }

        if (options.Value.RequireEmailVerification && !user.EmailVerified)
        {
            return new InvalidCredentials("Please verify your email address before signing in.");
        }

        user.FailedLoginCount = 0;
        user.LockoutEndsAt = null;

        if (user.MfaEnabled && !string.IsNullOrWhiteSpace(user.EncryptedTotpSecret))
        {
            dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
            {
                FamilyId = user.FamilyId,
                UserId = user.Id,
                EventType = "auth.mfa_challenge_issued",
                Detail = "Password verified; awaiting second factor.",
                IpAddress = ipAddress,
                CreatedAt = now
            });
            await dbContext.SaveChangesAsync(cancellationToken);

            return new LoginMfaRequired(user.Id, user.Email, user.SecurityStamp);
        }

        user.LastLoginAt = now;
        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "auth.login_succeeded",
            Detail = "Signed in with password.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new LoginAuthenticated(
            user.Id,
            user.FamilyId,
            user.Family.Name,
            user.Email,
            user.DisplayName,
            user.Role,
            user.SecurityStamp,
            user.MfaEnabled,
            user.EmailVerified);
    }

    public async Task<MfaVerifyOutcome> VerifyMfaLoginAsync(
        Guid pendingUserId,
        string pendingSecurityStamp,
        VerifyMfaRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();

        var user = await dbContext.Users
            .Include(u => u.Family)
            .Include(u => u.RecoveryCodes)
            .FirstOrDefaultAsync(u => u.Id == pendingUserId, cancellationToken);

        if (user is null ||
            !user.MfaEnabled ||
            string.IsNullOrWhiteSpace(user.EncryptedTotpSecret) ||
            !string.Equals(user.SecurityStamp, pendingSecurityStamp, StringComparison.Ordinal))
        {
            return new MfaChallengeInvalid("Your two-factor challenge expired. Please sign in again.");
        }

        if (user.LockoutEndsAt is { } lockoutUntil && lockoutUntil > now)
        {
            var minutesLeft = Math.Max(1, (int)Math.Ceiling((lockoutUntil - now).TotalMinutes));
            return new AccountLockedOut(
                lockoutUntil,
                $"Too many failed attempts. Please try again in {minutesLeft} {(minutesLeft == 1 ? "minute" : "minutes")}.");
        }

        var usedRecoveryCode = false;
        if (request.IsRecoveryCode)
        {
            var normalized = NormalizeRecoveryCode(request.Code);
            var codeHash = credentialProtector.ComputeTokenHash(normalized, $"mfa-recovery:{user.Id:N}");
            var match = user.RecoveryCodes.FirstOrDefault(r => r.UsedAt is null && string.Equals(r.CodeHash, codeHash, StringComparison.Ordinal));

            if (match is null)
            {
                await RecordFailedAttemptAsync(user, "auth.mfa_failed", "Invalid recovery code.", ipAddress, now, cancellationToken);
                return user.LockoutEndsAt > now
                    ? new AccountLockedOut(user.LockoutEndsAt.Value, $"Account temporarily locked for {options.Value.LockoutMinutes} minutes.")
                    : new InvalidMfaCode("Invalid or already-used recovery code.");
            }

            match.UsedAt = now;
            usedRecoveryCode = true;
        }
        else
        {
            var secret = credentialProtector.Unprotect(user.EncryptedTotpSecret, MfaSecretContext(user.Id));
            var validTotp = totpService.TryValidateCode(secret, request.Code, now, out var matchedStep);

            if (!validTotp || (user.LastUsedTotpStep is { } lastStep && matchedStep <= lastStep))
            {
                var reason = validTotp
                    ? "That 6-digit code was already used. Wait for the next code in your authenticator app."
                    : "Invalid 6-digit authenticator code.";

                await RecordFailedAttemptAsync(user, "auth.mfa_failed", reason, ipAddress, now, cancellationToken);
                return user.LockoutEndsAt > now
                    ? new AccountLockedOut(user.LockoutEndsAt.Value, $"Account temporarily locked for {options.Value.LockoutMinutes} minutes.")
                    : new InvalidMfaCode(reason);
            }

            user.LastUsedTotpStep = matchedStep;
        }

        user.FailedLoginCount = 0;
        user.LockoutEndsAt = null;
        user.LastLoginAt = now;

        var remainingRecoveryCodes = user.RecoveryCodes.Count(r => r.UsedAt is null);

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = usedRecoveryCode ? "auth.login_mfa_recovery" : "auth.login_mfa_totp",
            Detail = usedRecoveryCode
                ? $"Signed in using a single-use recovery code ({remainingRecoveryCodes} remaining)."
                : "Signed in with password + TOTP authenticator.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new MfaVerified(
            user.Id,
            user.FamilyId,
            user.Family.Name,
            user.Email,
            user.DisplayName,
            user.Role,
            user.SecurityStamp,
            user.EmailVerified,
            usedRecoveryCode,
            remainingRecoveryCodes);
    }

    public async Task<MfaSetupResponse> BeginMfaSetupAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("User not found.");

        var base32Secret = totpService.GenerateBase32Secret();
        user.PendingEncryptedTotpSecret = credentialProtector.Protect(base32Secret, PendingMfaSecretContext(user.Id));
        await dbContext.SaveChangesAsync(cancellationToken);

        var issuer = options.Value.AppName;
        var otpAuthUri = totpService.BuildOtpAuthUri(issuer, user.Email, base32Secret);
        var qrSvg = totpService.GenerateQrCodeSvg(otpAuthUri);

        return new MfaSetupResponse(
            FormatSecretForHumans(base32Secret),
            otpAuthUri,
            qrSvg,
            issuer,
            user.Email);
    }

    public async Task<MfaConfirmOutcome> ConfirmMfaSetupAsync(
        Guid userId,
        string code,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var user = await dbContext.Users
            .Include(u => u.RecoveryCodes)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("User not found.");

        if (string.IsNullOrWhiteSpace(user.PendingEncryptedTotpSecret))
        {
            return new MfaNotPending("Start two-factor setup first to generate a secret and QR code.");
        }

        var pendingSecret = credentialProtector.Unprotect(user.PendingEncryptedTotpSecret, PendingMfaSecretContext(user.Id));
        if (!totpService.TryValidateCode(pendingSecret, code, now, out var matchedStep))
        {
            return new InvalidMfaCode("That 6-digit code did not match. Check your authenticator app clock and try again.");
        }

        user.EncryptedTotpSecret = credentialProtector.Protect(pendingSecret, MfaSecretContext(user.Id));
        user.PendingEncryptedTotpSecret = null;
        user.MfaEnabled = true;
        user.LastUsedTotpStep = matchedStep;
        user.SecurityStamp = GenerateSecurityStamp();

        var plaintextCodes = ReplaceRecoveryCodes(user, now);

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "mfa.enabled",
            Detail = "Enabled TOTP two-factor authentication and generated 8 recovery codes.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new MfaActivated(user.SecurityStamp, plaintextCodes);
    }

    public async Task<MfaDisableOutcome> DisableMfaAsync(
        Guid userId,
        DisableMfaRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var user = await dbContext.Users
            .Include(u => u.RecoveryCodes)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("User not found.");

        if (!user.MfaEnabled || string.IsNullOrWhiteSpace(user.EncryptedTotpSecret))
        {
            return new MfaNotEnabled("Two-factor authentication is not currently enabled.");
        }

        if (!passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash))
        {
            return new InvalidCredentials("Current password is incorrect.");
        }

        var secondFactorValid = false;
        if (request.IsRecoveryCode)
        {
            var codeHash = credentialProtector.ComputeTokenHash(NormalizeRecoveryCode(request.Code), $"mfa-recovery:{user.Id:N}");
            secondFactorValid = user.RecoveryCodes.Any(r => r.UsedAt is null && string.Equals(r.CodeHash, codeHash, StringComparison.Ordinal));
        }
        else
        {
            var secret = credentialProtector.Unprotect(user.EncryptedTotpSecret, MfaSecretContext(user.Id));
            secondFactorValid = totpService.TryValidateCode(secret, request.Code, now, out _);
        }

        if (!secondFactorValid)
        {
            return new InvalidMfaCode("Invalid authenticator or recovery code.");
        }

        user.MfaEnabled = false;
        user.EncryptedTotpSecret = null;
        user.PendingEncryptedTotpSecret = null;
        user.LastUsedTotpStep = null;
        user.SecurityStamp = GenerateSecurityStamp();

        foreach (var existing in user.RecoveryCodes.ToList())
        {
            dbContext.MfaRecoveryCodes.Remove(existing);
        }

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "mfa.disabled",
            Detail = "Disabled TOTP two-factor authentication.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new MfaDisabled(user.SecurityStamp);
    }

    public async Task<RegenerateRecoveryCodesOutcome> RegenerateRecoveryCodesAsync(
        Guid userId,
        RegenerateRecoveryCodesRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var user = await dbContext.Users
            .Include(u => u.RecoveryCodes)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("User not found.");

        if (!user.MfaEnabled || string.IsNullOrWhiteSpace(user.EncryptedTotpSecret))
        {
            return new MfaNotEnabled("Enable two-factor authentication before generating recovery codes.");
        }

        if (!passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash))
        {
            return new InvalidCredentials("Current password is incorrect.");
        }

        var secret = credentialProtector.Unprotect(user.EncryptedTotpSecret, MfaSecretContext(user.Id));
        if (!totpService.TryValidateCode(secret, request.Code, now, out _))
        {
            return new InvalidMfaCode("Invalid 6-digit authenticator code.");
        }

        var codes = ReplaceRecoveryCodes(user, now);

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "mfa.recovery_codes_regenerated",
            Detail = "Generated 8 new single-use recovery codes and invalidated previous codes.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new RecoveryCodesRegenerated(codes);
    }

    public async Task<PasswordChangeOutcome> ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var passwordError = ValidatePasswordStrength(request.NewPassword);
        if (passwordError is not null)
        {
            return new WeakPassword(passwordError);
        }

        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("User not found.");

        if (!passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash))
        {
            return new InvalidCredentials("Current password is incorrect.");
        }

        var now = timeProvider.GetUtcNow();
        user.PasswordHash = passwordHasher.HashPassword(request.NewPassword);
        user.SecurityStamp = GenerateSecurityStamp();

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "auth.password_changed",
            Detail = "Password updated and all other sessions invalidated.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new PasswordChanged(user.SecurityStamp);
    }

    /// <summary>
    /// Initiates a password reset without revealing whether the email exists.
    /// Generates a 256-bit single-use token (valid 1 hour), stores only its HMAC hash, and dispatches the email.
    /// </summary>
    public async Task<string?> RequestPasswordResetAsync(
        string email,
        string? ipAddress,
        bool exposeDevToken,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = NormalizeEmail(email);
        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (user is null)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var rawToken = GenerateUrlSafeToken(32);
        user.PasswordResetTokenHash = credentialProtector.ComputeTokenHash(rawToken, "password-reset");
        user.PasswordResetExpiresAt = now.AddHours(1);

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "auth.password_reset_requested",
            Detail = $"Password reset link requested for {user.Email}.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await emailSender.SendPasswordResetAsync(user.Email, user.DisplayName, rawToken, cancellationToken);

        return exposeDevToken ? rawToken : null;
    }

    public async Task<PasswordResetOutcome> ResetPasswordAsync(
        ResetPasswordRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var passwordError = ValidatePasswordStrength(request.NewPassword);
        if (passwordError is not null)
        {
            return new WeakPassword(passwordError);
        }

        var now = timeProvider.GetUtcNow();
        var tokenHash = credentialProtector.ComputeTokenHash(request.Token, "password-reset");

        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.PasswordResetTokenHash == tokenHash, cancellationToken);

        if (user is null ||
            user.PasswordResetExpiresAt is null ||
            user.PasswordResetExpiresAt <= now)
        {
            return new PasswordResetTokenInvalid("This password reset link is invalid or has expired.");
        }

        user.PasswordHash = passwordHasher.HashPassword(request.NewPassword);
        user.PasswordResetTokenHash = null;
        user.PasswordResetExpiresAt = null;
        user.FailedLoginCount = 0;
        user.LockoutEndsAt = null;
        user.EmailVerified = true; // Proved control of the email inbox
        user.SecurityStamp = GenerateSecurityStamp();

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = "auth.password_reset_completed",
            Detail = "Password reset via email link; all previous sessions invalidated.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new PasswordResetSucceeded(user.Email);
    }

    public async Task<AuthenticatedUserDto?> ValidateSessionAsync(
        Guid userId,
        string securityStamp,
        CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .AsNoTracking()
            .Include(u => u.Family)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null || !string.Equals(user.SecurityStamp, securityStamp, StringComparison.Ordinal))
        {
            return null;
        }

        return new AuthenticatedUserDto(
            user.Id,
            user.FamilyId,
            user.Family.Name,
            user.Email,
            user.DisplayName,
            user.Role,
            user.EmailVerified,
            user.MfaEnabled);
    }

    public static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    public static string GenerateUrlSafeToken(int byteCount = 32)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string GenerateSecurityStamp() =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private List<string> ReplaceRecoveryCodes(AppUser user, DateTimeOffset now)
    {
        foreach (var existing in user.RecoveryCodes.ToList())
        {
            dbContext.MfaRecoveryCodes.Remove(existing);
        }

        List<string> plaintextCodes = [with(capacity: RecoveryCodeCount)];
        for (var i = 0; i < RecoveryCodeCount; i++)
        {
            var code = GenerateSingleRecoveryCode();
            plaintextCodes.Add(code);

            var normalized = NormalizeRecoveryCode(code);
            dbContext.MfaRecoveryCodes.Add(new MfaRecoveryCode
            {
                UserId = user.Id,
                CodeHash = credentialProtector.ComputeTokenHash(normalized, $"mfa-recovery:{user.Id:N}"),
                CreatedAt = now
            });
        }

        return plaintextCodes;
    }

    private async Task RecordFailedAttemptAsync(
        AppUser user,
        string eventType,
        string detail,
        string? ipAddress,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        user.FailedLoginCount++;
        if (user.FailedLoginCount >= Math.Max(3, options.Value.MaxFailedLoginAttempts))
        {
            user.LockoutEndsAt = now.AddMinutes(Math.Max(1, options.Value.LockoutMinutes));
            user.FailedLoginCount = 0;
            detail = $"{detail} Account locked for {options.Value.LockoutMinutes} minutes.";
        }

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = user.FamilyId,
            UserId = user.Id,
            EventType = eventType,
            Detail = detail,
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string? ValidatePasswordStrength(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 12)
        {
            return "Password must be at least 12 characters long.";
        }

        var hasLower = password.Any(char.IsLower);
        var hasUpper = password.Any(char.IsUpper);
        var hasDigit = password.Any(char.IsDigit);
        var hasSymbol = password.Any(c => !char.IsLetterOrDigit(c));
        var categories = (hasLower ? 1 : 0) + (hasUpper ? 1 : 0) + (hasDigit ? 1 : 0) + (hasSymbol ? 1 : 0);

        if (categories < 3)
        {
            return "Password must include at least 3 of: lowercase letters, uppercase letters, numbers, and symbols.";
        }

        return null;
    }

    private static string GenerateSingleRecoveryCode()
    {
        Span<char> chars = stackalloc char[9];
        for (var i = 0; i < 8; i++)
        {
            var idx = RandomNumberGenerator.GetInt32(RecoveryCodeAlphabet.Length);
            chars[i < 4 ? i : i + 1] = RecoveryCodeAlphabet[idx];
        }

        chars[4] = '-';
        return new string(chars);
    }

    private static string NormalizeRecoveryCode(string code) =>
        new([.. code.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit)]);

    private static string FormatSecretForHumans(string base32)
    {
        List<string> chunks = [];
        for (var i = 0; i < base32.Length; i += 4)
        {
            chunks.Add(base32.Substring(i, Math.Min(4, base32.Length - i)));
        }

        return string.Join(' ', chunks);
    }

    private static string MfaSecretContext(Guid userId) => $"user:{userId:N}:totp";

    private static string PendingMfaSecretContext(Guid userId) => $"user:{userId:N}:totp-pending";
}
