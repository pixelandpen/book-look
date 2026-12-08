namespace BookLook.Domain.Entities;

/// <summary>
/// Multi-tenant isolation boundary representing one family / household account in Book Look SaaS.
/// Every library card, checkout history record, rating, hold, and invitation is scoped to a single Family.
/// </summary>
public sealed class Family
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    public int AlmostDueThresholdDays { get; set; } = 3;

    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<AppUser> Users { get; } = [];

    public ICollection<HouseholdMember> Members { get; } = [];

    public ICollection<FamilyInvitation> Invitations { get; } = [];
}
