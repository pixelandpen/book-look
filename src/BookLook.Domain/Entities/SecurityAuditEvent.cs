namespace BookLook.Domain.Entities;

/// <summary>
/// Immutable security audit trail for authentication, MFA, family membership, and data-access events.
/// Never stores plaintext passwords, PINs, card numbers, or TOTP secrets.
/// </summary>
public sealed class SecurityAuditEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid? FamilyId { get; set; }

    public Guid? UserId { get; set; }

    public required string EventType { get; set; }

    public string? Detail { get; set; }

    public string? IpAddress { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
