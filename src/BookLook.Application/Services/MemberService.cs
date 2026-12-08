using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using BookLook.Domain.Entities;
using BookLook.Domain.Unions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BookLook.Application.Services;

public sealed class MemberService(
    IBookLookDbContext dbContext,
    ITenantContext tenantContext,
    ICredentialProtector credentialProtector,
    IDashboardCache dashboardCache,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options)
{
    public static string FullNamePurpose(Guid familyId) => $"family:{familyId:N}:member:fullname";

    public static string CardNumberPurpose(Guid familyId) => $"family:{familyId:N}:member:card";

    public static string PasswordPurpose(Guid familyId) => $"family:{familyId:N}:member:pin";

    public async Task<IReadOnlyList<MemberDto>> ListMembersAsync(CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var threshold = await GetFamilyThresholdAsync(familyId, cancellationToken);

        var members = await dbContext.HouseholdMembers
            .AsNoTracking()
            .Where(m => m.FamilyId == familyId)
            .Include(m => m.Checkouts)
            .Include(m => m.Holds)
            .OrderBy(m => m.DisplayName)
            .ThenBy(m => m.LibrarySystem)
            .ToListAsync(cancellationToken);

        List<MemberDto> result = [with(capacity: members.Count), .. members.Select(m => CheckoutMapper.ToDto(m, today, threshold))];
        return result;
    }

    public async Task<CreateMemberOutcome> CreateMemberAsync(
        CreateMemberRequest request,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var normalizedCard = StripSpaces(request.CardNumber);
        var cardHash = credentialProtector.ComputeCardHash(familyId, request.LibrarySystem, normalizedCard);
        var masked = credentialProtector.MaskCardNumber(normalizedCard);

        var duplicate = await dbContext.HouseholdMembers
            .AsNoTracking()
            .AnyAsync(m => m.FamilyId == familyId && m.CardNumberHash == cardHash, cancellationToken);

        if (duplicate)
        {
            return new DuplicateCardOnLibrary(request.LibrarySystem, masked);
        }

        var now = timeProvider.GetUtcNow();
        var member = new HouseholdMember
        {
            FamilyId = familyId,
            DisplayName = request.DisplayName.Trim(),
            LibrarySystem = request.LibrarySystem,
            EncryptedFullName = credentialProtector.Protect(request.FullName.Trim(), FullNamePurpose(familyId)),
            EncryptedCardNumber = credentialProtector.Protect(normalizedCard, CardNumberPurpose(familyId)),
            EncryptedPassword = credentialProtector.Protect(request.Password, PasswordPurpose(familyId)),
            CardNumberHash = cardHash,
            MaskedCardNumber = masked,
            AutoRenewAlmostDue = request.AutoRenewAlmostDue,
            IsActive = true,
            CreatedAt = now
        };

        dbContext.HouseholdMembers.Add(member);
        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = familyId,
            UserId = tenantContext.UserId,
            EventType = "card.added",
            Detail = $"Added {request.LibrarySystem} card {masked} for '{member.DisplayName}'.",
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(familyId, cancellationToken);

        return new MemberCreated(member.Id, member.DisplayName, member.LibrarySystem, member.MaskedCardNumber);
    }

    public async Task<MemberDto?> UpdateMemberAsync(
        Guid memberId,
        UpdateMemberRequest request,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var member = await dbContext.HouseholdMembers
            .Include(m => m.Checkouts)
            .Include(m => m.Holds)
            .FirstOrDefaultAsync(m => m.Id == memberId && m.FamilyId == familyId, cancellationToken);

        if (member is null)
        {
            return null;
        }

        member.DisplayName = request.DisplayName.Trim();
        member.AutoRenewAlmostDue = request.AutoRenewAlmostDue;
        member.IsActive = request.IsActive;

        if (!string.IsNullOrWhiteSpace(request.FullName))
        {
            member.EncryptedFullName = credentialProtector.Protect(request.FullName.Trim(), FullNamePurpose(familyId));
        }

        if (!string.IsNullOrWhiteSpace(request.CardNumber))
        {
            var normalizedCard = StripSpaces(request.CardNumber);
            member.EncryptedCardNumber = credentialProtector.Protect(normalizedCard, CardNumberPurpose(familyId));
            member.CardNumberHash = credentialProtector.ComputeCardHash(familyId, member.LibrarySystem, normalizedCard);
            member.MaskedCardNumber = credentialProtector.MaskCardNumber(normalizedCard);
        }

        if (!string.IsNullOrWhiteSpace(request.Password))
        {
            member.EncryptedPassword = credentialProtector.Protect(request.Password, PasswordPurpose(familyId));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(familyId, cancellationToken);

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var threshold = await GetFamilyThresholdAsync(familyId, cancellationToken);
        return CheckoutMapper.ToDto(member, today, threshold);
    }

    public async Task<bool> DeleteMemberAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var member = await dbContext.HouseholdMembers
            .FirstOrDefaultAsync(m => m.Id == memberId && m.FamilyId == familyId, cancellationToken);

        if (member is null)
        {
            return false;
        }

        dbContext.HouseholdMembers.Remove(member);
        dbContext.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            FamilyId = familyId,
            UserId = tenantContext.UserId,
            EventType = "card.removed",
            Detail = $"Removed {member.LibrarySystem} card {member.MaskedCardNumber} ('{member.DisplayName}').",
            CreatedAt = timeProvider.GetUtcNow()
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(familyId, cancellationToken);
        return true;
    }

    private async Task<int> GetFamilyThresholdAsync(Guid familyId, CancellationToken cancellationToken)
    {
        var threshold = await dbContext.Families
            .AsNoTracking()
            .Where(f => f.Id == familyId)
            .Select(f => (int?)f.AlmostDueThresholdDays)
            .FirstOrDefaultAsync(cancellationToken);

        return threshold ?? options.Value.AlmostDueThresholdDays;
    }

    private static string StripSpaces(string cardNumber) =>
        new([.. cardNumber.Trim().Where(c => !char.IsWhiteSpace(c))]);
}
