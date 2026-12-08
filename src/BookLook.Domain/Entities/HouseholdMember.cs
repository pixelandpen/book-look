using BookLook.Domain.Enums;

namespace BookLook.Domain.Entities;

/// <summary>
/// Represents one household member's library card account at either KPL or WPL.
/// Card number and password/PIN are stored exclusively as AES-256-GCM ciphertext.
/// </summary>
public sealed class HouseholdMember
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid FamilyId { get; set; }

    public Family Family { get; set; } = null!;

    public required string DisplayName { get; set; }

    public LibrarySystem LibrarySystem { get; set; }

    /// <summary>AES-256-GCM encrypted "First and Last Name" required by the KPL/WPL CAS login form.</summary>
    public required string EncryptedFullName { get; set; }

    /// <summary>AES-256-GCM encrypted library card barcode/number (stored without spaces).</summary>
    public required string EncryptedCardNumber { get; set; }

    /// <summary>AES-256-GCM encrypted library account Personal Identification Number (PIN).</summary>
    public required string EncryptedPassword { get; set; }

    /// <summary>Deterministic keyed hash of (LibrarySystem + normalized card number) for uniqueness checks.</summary>
    public required string CardNumberHash { get; set; }

    /// <summary>Safe redacted display string, e.g. "••••1234".</summary>
    public required string MaskedCardNumber { get; set; }

    /// <summary>Whether scheduled sync should attempt to auto-renew eligible almost-due items.</summary>
    public bool AutoRenewAlmostDue { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSyncedAt { get; set; }

    public string? LastSyncStatus { get; set; }

    public string? LastSyncError { get; set; }

    public string? HomeLibrary { get; set; }

    public DateOnly? CardExpiresOn { get; set; }

    public decimal FinesBalance { get; set; }

    public ICollection<CheckoutRecord> Checkouts { get; } = [];

    public ICollection<HoldRecord> Holds { get; } = [];
}
