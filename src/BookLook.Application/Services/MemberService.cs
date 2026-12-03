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
    ICredentialProtector credentialProtector,
    IDashboardCache dashboardCache,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options)
{
    public async Task<IReadOnlyList<MemberDto>> ListMembersAsync(CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var threshold = options.Value.AlmostDueThresholdDays;

        var members = await dbContext.HouseholdMembers
            .AsNoTracking()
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
        var normalizedCard = StripSpaces(request.CardNumber);
        var cardHash = credentialProtector.ComputeCardHash(request.LibrarySystem, normalizedCard);
        var masked = credentialProtector.MaskCardNumber(normalizedCard);

        var duplicate = await dbContext.HouseholdMembers
            .AsNoTracking()
            .AnyAsync(m => m.CardNumberHash == cardHash, cancellationToken);

        if (duplicate)
        {
            return new DuplicateCardOnLibrary(request.LibrarySystem, masked);
        }

        var member = new HouseholdMember
        {
            DisplayName = request.DisplayName.Trim(),
            LibrarySystem = request.LibrarySystem,
            EncryptedFullName = credentialProtector.Protect(request.FullName.Trim()),
            EncryptedCardNumber = credentialProtector.Protect(normalizedCard),
            EncryptedPassword = credentialProtector.Protect(request.Password),
            CardNumberHash = cardHash,
            MaskedCardNumber = masked,
            AutoRenewAlmostDue = request.AutoRenewAlmostDue,
            IsActive = true,
            CreatedAt = timeProvider.GetUtcNow()
        };

        dbContext.HouseholdMembers.Add(member);
        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(cancellationToken);

        return new MemberCreated(member.Id, member.DisplayName, member.LibrarySystem, member.MaskedCardNumber);
    }

    public async Task<MemberDto?> UpdateMemberAsync(
        Guid memberId,
        UpdateMemberRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await dbContext.HouseholdMembers
            .Include(m => m.Checkouts)
            .Include(m => m.Holds)
            .FirstOrDefaultAsync(m => m.Id == memberId, cancellationToken);

        if (member is null)
        {
            return null;
        }

        member.DisplayName = request.DisplayName.Trim();
        member.AutoRenewAlmostDue = request.AutoRenewAlmostDue;
        member.IsActive = request.IsActive;

        if (!string.IsNullOrWhiteSpace(request.FullName))
        {
            member.EncryptedFullName = credentialProtector.Protect(request.FullName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.CardNumber))
        {
            var normalizedCard = StripSpaces(request.CardNumber);
            member.EncryptedCardNumber = credentialProtector.Protect(normalizedCard);
            member.CardNumberHash = credentialProtector.ComputeCardHash(member.LibrarySystem, normalizedCard);
            member.MaskedCardNumber = credentialProtector.MaskCardNumber(normalizedCard);
        }

        if (!string.IsNullOrWhiteSpace(request.Password))
        {
            member.EncryptedPassword = credentialProtector.Protect(request.Password);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(cancellationToken);

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        return CheckoutMapper.ToDto(member, today, options.Value.AlmostDueThresholdDays);
    }

    private static string StripSpaces(string cardNumber) =>
        new([.. cardNumber.Trim().Where(c => !char.IsWhiteSpace(c))]);

    public async Task<bool> DeleteMemberAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var member = await dbContext.HouseholdMembers
            .FirstOrDefaultAsync(m => m.Id == memberId, cancellationToken);

        if (member is null)
        {
            return false;
        }

        dbContext.HouseholdMembers.Remove(member);
        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(cancellationToken);
        return true;
    }
}
