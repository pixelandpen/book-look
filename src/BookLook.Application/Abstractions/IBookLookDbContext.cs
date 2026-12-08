using BookLook.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace BookLook.Application.Abstractions;

public interface IBookLookDbContext
{
    DbSet<Family> Families { get; }

    DbSet<AppUser> Users { get; }

    DbSet<MfaRecoveryCode> MfaRecoveryCodes { get; }

    DbSet<FamilyInvitation> FamilyInvitations { get; }

    DbSet<SecurityAuditEvent> SecurityAuditEvents { get; }

    DbSet<HouseholdMember> HouseholdMembers { get; }

    DbSet<CatalogItem> CatalogItems { get; }

    DbSet<CheckoutRecord> CheckoutRecords { get; }

    DbSet<HoldRecord> HoldRecords { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
