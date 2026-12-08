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
/// Manages family tenant settings, member invitations, security audit history,
/// PIPEDA/GDPR data exports, and account/family erasure.
/// </summary>
public sealed class FamilyAccountService(
    IBookLookDbContext dbContext,
    ITenantContext tenantContext,
    IPasswordHasher passwordHasher,
    ICredentialProtector credentialProtector,
    IEmailSender emailSender,
    IDashboardCache dashboardCache,
    MemberService memberService,
    CheckoutService checkoutService,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options)
{
    public async Task<AccountOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var userId = tenantContext.RequireUserId();
        var now = timeProvider.GetUtcNow();

        var family = await dbContext.Families
            .AsNoTracking()
            .FirstAsync(f => f.Id == familyId, cancellationToken);

        var users = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.FamilyId == familyId)
            .OrderBy(u => u.Role)
            .ThenBy(u => u.DisplayName)
            .ToListAsync(cancellationToken);

        var current = users.Single(u => u.Id == userId);

        var unusedRecoveryCodes = await dbContext.MfaRecoveryCodes
            .AsNoTracking()
            .CountAsync(r => r.UserId == userId && r.UsedAt == null, cancellationToken);

        var invitations = (await dbContext.FamilyInvitations
            .AsNoTracking()
            .Where(i => i.FamilyId == familyId && i.AcceptedAt == null)
            .Select(i => new PendingInvitationDto(i.Id, i.Email, i.Role, i.CreatedAt, i.ExpiresAt))
            .ToListAsync(cancellationToken))
            .Where(i => i.ExpiresAt > now)
            .OrderByDescending(i => i.CreatedAt)
            .ToList();

        var auditEvents = (await dbContext.SecurityAuditEvents
            .AsNoTracking()
            .Where(e => e.FamilyId == familyId)
            .OrderByDescending(e => e.Id)
            .Take(25)
            .Select(e => new SecurityAuditEventDto(e.Id, e.EventType, e.Detail, e.IpAddress, e.CreatedAt))
            .ToListAsync(cancellationToken))
            .OrderByDescending(e => e.CreatedAt)
            .ToList();

        return new AccountOverviewResponse(
            CurrentUser: new AuthenticatedUserDto(
                current.Id,
                family.Id,
                family.Name,
                current.Email,
                current.DisplayName,
                current.Role,
                current.EmailVerified,
                current.MfaEnabled),
            AlmostDueThresholdDays: family.AlmostDueThresholdDays,
            UnusedRecoveryCodesCount: unusedRecoveryCodes,
            FamilyUsers: [.. users.Select(u => new FamilyUserDto(
                u.Id, u.Email, u.DisplayName, u.Role, u.EmailVerified, u.MfaEnabled, u.CreatedAt, u.LastLoginAt))],
            PendingInvitations: invitations,
            RecentAuditEvents: auditEvents);
    }

    public async Task<bool> UpdateFamilySettingsAsync(
        UpdateFamilySettingsRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var userId = tenantContext.RequireUserId();

        if (tenantContext.Role != FamilyRole.Owner)
        {
            return false;
        }

        var family = await dbContext.Families
            .FirstOrDefaultAsync(f => f.Id == familyId, cancellationToken);

        if (family is null)
        {
            return false;
        }

        family.Name = request.FamilyName.Trim();
        family.AlmostDueThresholdDays = Math.Clamp(request.AlmostDueThresholdDays, 1, 14);

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = familyId,
            UserId = userId,
            EventType = "family.settings_updated",
            Detail = $"Updated family name to '{family.Name}' and almost-due threshold to {family.AlmostDueThresholdDays} days.",
            IpAddress = ipAddress,
            CreatedAt = timeProvider.GetUtcNow()
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(familyId, cancellationToken);
        return true;
    }

    public async Task<InvitationCreateOutcome> CreateInvitationAsync(
        CreateInvitationRequest request,
        string? ipAddress,
        bool exposeDevToken,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var userId = tenantContext.RequireUserId();

        if (tenantContext.Role != FamilyRole.Owner)
        {
            return new ForbiddenRole("Only a family owner can invite new members.");
        }

        var email = request.Email.Trim();
        var normalizedEmail = AuthService.NormalizeEmail(email);

        var alreadyRegistered = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (alreadyRegistered)
        {
            return new EmailAlreadyRegistered(email);
        }

        var family = await dbContext.Families
            .AsNoTracking()
            .FirstAsync(f => f.Id == familyId, cancellationToken);

        var inviter = await dbContext.Users
            .AsNoTracking()
            .FirstAsync(u => u.Id == userId, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var expiresAt = now.AddDays(Math.Max(1, options.Value.InvitationExpiryDays));
        var rawToken = AuthService.GenerateUrlSafeToken(32);
        var tokenHash = credentialProtector.ComputeTokenHash(rawToken, "family-invite");

        var invitation = new FamilyInvitation
        {
            FamilyId = familyId,
            InvitedByUserId = userId,
            Email = email,
            NormalizedEmail = normalizedEmail,
            Role = request.Role,
            TokenHash = tokenHash,
            CreatedAt = now,
            ExpiresAt = expiresAt
        };

        dbContext.FamilyInvitations.Add(invitation);
        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = familyId,
            UserId = userId,
            EventType = "family.invitation_created",
            Detail = $"Invited {email} as {request.Role}.",
            IpAddress = ipAddress,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await emailSender.SendFamilyInvitationAsync(email, family.Name, inviter.DisplayName, rawToken, cancellationToken);

        return new InvitationCreated(
            invitation.Id,
            invitation.Email,
            invitation.Role,
            invitation.ExpiresAt,
            exposeDevToken ? rawToken : null);
    }

    public async Task<bool> RevokeInvitationAsync(
        Guid invitationId,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var userId = tenantContext.RequireUserId();

        if (tenantContext.Role != FamilyRole.Owner)
        {
            return false;
        }

        var invitation = await dbContext.FamilyInvitations
            .FirstOrDefaultAsync(i => i.Id == invitationId && i.FamilyId == familyId, cancellationToken);

        if (invitation is null)
        {
            return false;
        }

        dbContext.FamilyInvitations.Remove(invitation);
        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = familyId,
            UserId = userId,
            EventType = "family.invitation_revoked",
            Detail = $"Revoked pending invitation for {invitation.Email}.",
            IpAddress = ipAddress,
            CreatedAt = timeProvider.GetUtcNow()
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<FamilyExportDto> ExportFamilyDataAsync(
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var userId = tenantContext.RequireUserId();
        var now = timeProvider.GetUtcNow();

        var family = await dbContext.Families
            .AsNoTracking()
            .FirstAsync(f => f.Id == familyId, cancellationToken);

        var users = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.FamilyId == familyId)
            .OrderBy(u => u.DisplayName)
            .Select(u => new FamilyUserDto(
                u.Id, u.Email, u.DisplayName, u.Role, u.EmailVerified, u.MfaEnabled, u.CreatedAt, u.LastLoginAt))
            .ToListAsync(cancellationToken);

        var members = await memberService.ListMembersAsync(cancellationToken);
        var checkouts = await checkoutService.GetCheckoutsAsync(status: "all", cancellationToken: cancellationToken);
        var holds = await checkoutService.GetHoldsAsync(cancellationToken: cancellationToken);

        var auditEvents = (await dbContext.SecurityAuditEvents
            .AsNoTracking()
            .Where(e => e.FamilyId == familyId)
            .OrderByDescending(e => e.Id)
            .Take(200)
            .Select(e => new SecurityAuditEventDto(e.Id, e.EventType, e.Detail, e.IpAddress, e.CreatedAt))
            .ToListAsync(cancellationToken))
            .OrderByDescending(e => e.CreatedAt)
            .ToList();

        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = familyId,
            UserId = userId,
            EventType = "account.data_exported",
            Detail = "Exported family library data (masked cards, checkouts, holds, ratings).",
            IpAddress = ipAddress,
            CreatedAt = now
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        return new FamilyExportDto(
            ExportedAt: now,
            FamilyName: family.Name,
            AlmostDueThresholdDays: family.AlmostDueThresholdDays,
            Users: users,
            LibraryCards: members,
            Checkouts: checkouts,
            Holds: holds,
            AuditEvents: auditEvents);
    }

    public async Task<(bool Succeeded, string? ErrorMessage)> DeleteAccountAsync(
        DeleteAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var userId = tenantContext.RequireUserId();

        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.Id == userId && u.FamilyId == familyId, cancellationToken);

        if (user is null)
        {
            return (false, "Account not found.");
        }

        if (!passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash))
        {
            return (false, "Current password is incorrect.");
        }

        if (request.DeleteEntireFamily)
        {
            if (user.Role != FamilyRole.Owner)
            {
                return (false, "Only a family owner can delete the entire family workspace.");
            }

            var family = await dbContext.Families
                .FirstOrDefaultAsync(f => f.Id == familyId, cancellationToken);

            if (family is not null)
            {
                dbContext.Families.Remove(family);
                await dbContext.SaveChangesAsync(cancellationToken);
                await dashboardCache.InvalidateAsync(familyId, cancellationToken);
            }

            return (true, null);
        }

        var familyUsers = await dbContext.Users
            .Where(u => u.FamilyId == familyId)
            .ToListAsync(cancellationToken);

        if (familyUsers.Count == 1)
        {
            // Last user in the family — delete the family workspace cleanly
            var family = await dbContext.Families
                .FirstOrDefaultAsync(f => f.Id == familyId, cancellationToken);
            if (family is not null)
            {
                dbContext.Families.Remove(family);
                await dbContext.SaveChangesAsync(cancellationToken);
                await dashboardCache.InvalidateAsync(familyId, cancellationToken);
            }

            return (true, null);
        }

        if (user.Role == FamilyRole.Owner && !familyUsers.Any(u => u.Role == FamilyRole.Owner && u.Id != userId))
        {
            return (false, "You are the only family owner. Either delete the entire family or invite another owner first.");
        }

        dbContext.Users.Remove(user);
        await dbContext.SaveChangesAsync(cancellationToken);
        return (true, null);
    }
}
