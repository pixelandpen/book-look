using BookLook.Domain.Enums;

namespace BookLook.Application.Abstractions;

/// <summary>
/// Scoped multi-tenant execution context populated from the authenticated user's claims
/// (or explicitly set for a family/system scope during background syncs and tests).
/// Used by EF Core Global Query Filters and Application services to guarantee strict tenant isolation.
/// </summary>
public interface ITenantContext
{
    Guid? FamilyId { get; }

    Guid? UserId { get; }

    string? Email { get; }

    FamilyRole? Role { get; }

    bool IsSystemScope { get; }

    Guid RequireFamilyId();

    Guid RequireUserId();
}

/// <summary>
/// Default scoped implementation of <see cref="ITenantContext"/>.
/// </summary>
public sealed class TenantContext : ITenantContext
{
    public Guid? FamilyId { get; private set; }

    public Guid? UserId { get; private set; }

    public string? Email { get; private set; }

    public FamilyRole? Role { get; private set; }

    public bool IsSystemScope { get; private set; }

    public void SetUser(Guid familyId, Guid userId, string email, FamilyRole role)
    {
        FamilyId = familyId;
        UserId = userId;
        Email = email;
        Role = role;
        IsSystemScope = false;
    }

    public void SetFamilyScope(Guid familyId)
    {
        FamilyId = familyId;
        UserId = null;
        Email = null;
        Role = null;
        IsSystemScope = false;
    }

    public void SetSystemScope()
    {
        FamilyId = null;
        UserId = null;
        Email = null;
        Role = null;
        IsSystemScope = true;
    }

    public Guid RequireFamilyId() =>
        FamilyId ?? throw new UnauthorizedAccessException("An authenticated family tenant context is required.");

    public Guid RequireUserId() =>
        UserId ?? throw new UnauthorizedAccessException("An authenticated user context is required.");

    public static TenantContext ForFamily(Guid familyId, Guid? userId = null, FamilyRole role = FamilyRole.Owner)
    {
        var ctx = new TenantContext();
        if (userId is { } uid)
        {
            ctx.SetUser(familyId, uid, "member@example.test", role);
        }
        else
        {
            ctx.SetFamilyScope(familyId);
        }

        return ctx;
    }

    public static TenantContext System()
    {
        var ctx = new TenantContext();
        ctx.SetSystemScope();
        return ctx;
    }
}
