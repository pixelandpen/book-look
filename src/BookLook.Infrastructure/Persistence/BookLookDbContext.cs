using BookLook.Application.Abstractions;
using BookLook.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace BookLook.Infrastructure.Persistence;

public sealed class BookLookDbContext(DbContextOptions<BookLookDbContext> options)
    : DbContext(options), IBookLookDbContext
{
    public DbSet<HouseholdMember> HouseholdMembers => Set<HouseholdMember>();

    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();

    public DbSet<CheckoutRecord> CheckoutRecords => Set<CheckoutRecord>();

    public DbSet<HoldRecord> HoldRecords => Set<HoldRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<HouseholdMember>(entity =>
        {
            entity.ToTable("household_members");
            entity.HasKey(m => m.Id);

            entity.Property(m => m.DisplayName)
                .IsRequired()
                .HasMaxLength(80);

            entity.Property(m => m.LibrarySystem)
                .HasConversion<string>()
                .HasMaxLength(16);

            entity.Property(m => m.EncryptedFullName)
                .IsRequired()
                .HasMaxLength(512);

            entity.Property(m => m.EncryptedCardNumber)
                .IsRequired()
                .HasMaxLength(512);

            entity.Property(m => m.EncryptedPassword)
                .IsRequired()
                .HasMaxLength(512);

            entity.Property(m => m.CardNumberHash)
                .IsRequired()
                .HasMaxLength(128);

            entity.Property(m => m.MaskedCardNumber)
                .IsRequired()
                .HasMaxLength(32);

            entity.Property(m => m.LastSyncStatus)
                .HasMaxLength(32);

            entity.Property(m => m.LastSyncError)
                .HasMaxLength(500);

            entity.Property(m => m.HomeLibrary)
                .HasMaxLength(120);

            entity.Property(m => m.FinesBalance)
                .HasPrecision(10, 2);

            entity.HasIndex(m => m.CardNumberHash)
                .IsUnique();

            entity.HasIndex(m => new { m.DisplayName, m.LibrarySystem });
        });

        modelBuilder.Entity<CatalogItem>(entity =>
        {
            entity.ToTable("catalog_items");
            entity.HasKey(c => c.Id);

            entity.Property(c => c.LibrarySystem)
                .HasConversion<string>()
                .HasMaxLength(16);

            entity.Property(c => c.ExternalCatalogId)
                .IsRequired()
                .HasMaxLength(128);

            entity.Property(c => c.Title)
                .IsRequired()
                .HasMaxLength(300);

            entity.Property(c => c.Author)
                .HasMaxLength(200);

            entity.Property(c => c.MediaType)
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.Property(c => c.Isbn)
                .HasMaxLength(32);

            entity.Property(c => c.CallNumber)
                .HasMaxLength(64);

            entity.Property(c => c.Publisher)
                .HasMaxLength(160);

            entity.Property(c => c.CoverImageUrl)
                .HasMaxLength(500);

            entity.Property(c => c.CatalogUrl)
                .HasMaxLength(500);

            entity.HasIndex(c => new { c.LibrarySystem, c.ExternalCatalogId })
                .IsUnique();

            entity.HasIndex(c => c.Title);
            entity.HasIndex(c => c.Isbn);
        });

        modelBuilder.Entity<CheckoutRecord>(entity =>
        {
            entity.ToTable("checkout_records");
            entity.HasKey(r => r.Id);

            entity.Property(r => r.ExternalCheckoutId)
                .IsRequired()
                .HasMaxLength(128);

            entity.Property(r => r.RenewalBlockReason)
                .HasMaxLength(300);

            entity.Property(r => r.LastRenewalMessage)
                .HasMaxLength(300);

            // EF Core 11 complex type with lambda-chained nested property configuration & index
            entity.ComplexProperty(r => r.Feedback, fb =>
            {
                fb.Property(f => f.WasReadOrUsed).HasColumnName("feedback_was_read_or_used");
                fb.Property(f => f.Rating).HasColumnName("feedback_rating");
                fb.Property(f => f.Notes).HasColumnName("feedback_notes").HasMaxLength(500);
                fb.Property(f => f.UpdatedAt).HasColumnName("feedback_updated_at");
            });

            entity.HasIndex(r => r.Feedback.WasReadOrUsed);
            entity.HasIndex(r => new { r.HouseholdMemberId, r.ExternalCheckoutId, r.ReturnedOn });
            entity.HasIndex(r => r.DueDate);
            entity.HasIndex(r => r.ReturnedOn);

            entity.HasOne(r => r.HouseholdMember)
                .WithMany(m => m.Checkouts)
                .HasForeignKey(r => r.HouseholdMemberId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.CatalogItem)
                .WithMany(c => c.CheckoutRecords)
                .HasForeignKey(r => r.CatalogItemId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<HoldRecord>(entity =>
        {
            entity.ToTable("hold_records");
            entity.HasKey(h => h.Id);

            entity.Property(h => h.ExternalHoldId)
                .IsRequired()
                .HasMaxLength(128);

            entity.Property(h => h.Status)
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.Property(h => h.StatusText)
                .HasMaxLength(200);

            entity.Property(h => h.PickupLocation)
                .HasMaxLength(120);

            entity.HasIndex(h => new { h.HouseholdMemberId, h.ExternalHoldId, h.IsActive });
            entity.HasIndex(h => new { h.IsActive, h.Status });

            entity.HasOne(h => h.HouseholdMember)
                .WithMany(m => m.Holds)
                .HasForeignKey(h => h.HouseholdMemberId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(h => h.CatalogItem)
                .WithMany()
                .HasForeignKey(h => h.CatalogItemId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
