using BookLook.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace BookLook.Application.Abstractions;

public interface IBookLookDbContext
{
    DbSet<HouseholdMember> HouseholdMembers { get; }

    DbSet<CatalogItem> CatalogItems { get; }

    DbSet<CheckoutRecord> CheckoutRecords { get; }

    DbSet<HoldRecord> HoldRecords { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
