namespace BookLook.Domain.Entities;

/// <summary>
/// Single-use MFA recovery code stored exclusively as a keyed cryptographic hash.
/// </summary>
public sealed class MfaRecoveryCode
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public AppUser User { get; set; } = null!;

    public required string CodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public bool IsUnused => UsedAt is null;
}
