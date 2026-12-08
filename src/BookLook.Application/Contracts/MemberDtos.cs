using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using BookLook.Application.Abstractions;
using BookLook.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BookLook.Application.Contracts;

public sealed class CreateMemberRequest : IAsyncValidatableObject
{
    [Required(ErrorMessage = "Display name is required.")]
    [StringLength(80, MinimumLength = 1, ErrorMessage = "Display name must be between 1 and 80 characters.")]
    public required string DisplayName { get; init; }

    [Required(ErrorMessage = "First and last name (as on your library account) is required.")]
    [StringLength(120, MinimumLength = 2, ErrorMessage = "First and last name must be between 2 and 120 characters.")]
    public required string FullName { get; init; }

    [EnumDataType(typeof(LibrarySystem), ErrorMessage = "Library system must be Kpl or Wpl.")]
    public LibrarySystem LibrarySystem { get; init; }

    [Required(ErrorMessage = "Library card number is required.")]
    [StringLength(64, MinimumLength = 4, ErrorMessage = "Library card number must be between 4 and 64 characters.")]
    public required string CardNumber { get; init; }

    [Required(ErrorMessage = "Personal Identification Number (PIN) is required.")]
    [StringLength(128, MinimumLength = 2, ErrorMessage = "PIN must be between 2 and 128 characters.")]
    public required string Password { get; init; }

    public bool AutoRenewAlmostDue { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new InvalidOperationException("Use ValidateAsync for CreateMemberRequest.");

    public async IAsyncEnumerable<ValidationResult> ValidateAsync(
        ValidationContext validationContext,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var tenantContext = validationContext.GetRequiredService<ITenantContext>();
        if (tenantContext.FamilyId is not { } familyId)
        {
            yield break;
        }

        var dbContext = validationContext.GetRequiredService<IBookLookDbContext>();
        var protector = validationContext.GetRequiredService<ICredentialProtector>();

        var hash = protector.ComputeCardHash(familyId, LibrarySystem, CardNumber);
        var exists = await dbContext.HouseholdMembers
            .AsNoTracking()
            .AnyAsync(m => m.FamilyId == familyId && m.CardNumberHash == hash, cancellationToken);

        if (exists)
        {
            yield return new ValidationResult(
                $"This library card is already registered in your family for {LibrarySystem.DisplayName()}.",
                [nameof(CardNumber)]);
        }
    }
}

public sealed record UpdateMemberRequest(
    [property: Required, StringLength(80, MinimumLength = 1)] string DisplayName,
    [property: StringLength(120, MinimumLength = 2)] string? FullName,
    [property: StringLength(64, MinimumLength = 4)] string? CardNumber,
    [property: StringLength(128, MinimumLength = 2)] string? Password,
    bool AutoRenewAlmostDue,
    bool IsActive);

public sealed record MemberDto(
    Guid Id,
    string DisplayName,
    LibrarySystem LibrarySystem,
    string LibraryShortCode,
    string LibraryName,
    string PortalUrl,
    string MaskedCardNumber,
    bool AutoRenewAlmostDue,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSyncedAt,
    string? LastSyncStatus,
    string? LastSyncError,
    string? HomeLibrary,
    DateOnly? CardExpiresOn,
    decimal FinesBalance,
    int ActiveCheckoutCount,
    int OverdueCount,
    int AlmostDueCount,
    int ActiveHoldCount,
    int ReadyForPickupCount);
