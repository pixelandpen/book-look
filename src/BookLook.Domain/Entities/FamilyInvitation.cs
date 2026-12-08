using BookLook.Domain.Enums;

namespace BookLook.Domain.Entities;

/// <summary>
/// Time-limited, single-use invitation allowing another family member to register and join an existing <see cref="Family"/>.
/// Only the hashed token is stored in the database.
/// </summary>
public sealed class FamilyInvitation
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid FamilyId { get; set; }

    public Family Family { get; set; } = null!;

    public Guid InvitedByUserId { get; set; }

    public required string Email { get; set; }

    public required string NormalizedEmail { get; set; }

    public FamilyRole Role { get; set; } = FamilyRole.Member;

    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? AcceptedAt { get; set; }
}
