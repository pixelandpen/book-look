using BookLook.Domain.Enums;

namespace BookLook.Domain.Entities;

/// <summary>
/// Tracks an active or historical hold placed by a household member at KPL or WPL,
/// highlighting holds that are ready for pickup.
/// </summary>
public sealed class HoldRecord
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid FamilyId { get; set; }

    public Family Family { get; set; } = null!;

    public Guid HouseholdMemberId { get; set; }

    public HouseholdMember HouseholdMember { get; set; } = null!;

    public Guid CatalogItemId { get; set; }

    public CatalogItem CatalogItem { get; set; } = null!;

    public required string ExternalHoldId { get; set; }

    public HoldStatus Status { get; set; } = HoldStatus.Pending;

    public string? StatusText { get; set; }

    public string? PickupLocation { get; set; }

    public DateOnly? PickupByDate { get; set; }

    public int? QueuePosition { get; set; }

    public DateOnly? PlacedOn { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset LastSyncedAt { get; set; }
}
