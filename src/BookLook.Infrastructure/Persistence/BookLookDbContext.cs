using BookLook.Application.Abstractions;
using BookLook.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace BookLook.Infrastructure.Persistence;

public sealed class BookLookDbContext(
    DbContextOptions<BookLookDbContext> options,
    ITenantContext? tenantContext = null)
    : DbContext(options), IBookLookDbContext
{
    private Guid? CurrentFamilyId => tenantContext?.FamilyId;

    private bool IsSystemScope => tenantContext?.IsSystemScope ?? true;

    public DbSet<Family> Families => Set<Family>();

    public DbSet<AppUser> Users => Set<AppUser>();

    public DbSet<MfaRecoveryCode> MfaRecoveryCodes => Set<MfaRecoveryCode>();

    public DbSet<FamilyInvitation> FamilyInvitations => Set<FamilyInvitation>();

    public DbSet<SecurityAuditEvent> SecurityAuditEvents => Set<SecurityAuditEvent>();

    public DbSet<HouseholdMember> HouseholdMembers => Set<HouseholdMember>();

    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();

    public DbSet<CheckoutRecord> CheckoutRecords => Set<CheckoutRecord>();

    public DbSet<HoldRecord> HoldRecords => Set<HoldRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Family>(entity =>
        {
            entity.ToTable("families");
            entity.HasKey(f => f.Id);

            entity.Property(f => f.Name)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(f => f.AlmostDueThresholdDays)
                .HasDefaultValue(3);
        });

        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(u => u.Id);

            entity.Property(u => u.Email)
                .IsRequired()
                .HasMaxLength(254);

            entity.Property(u => u.NormalizedEmail)
                .IsRequired()
                .HasMaxLength(254);

            entity.Property(u => u.DisplayName)
                .IsRequired()
                .HasMaxLength(80);

            entity.Property(u => u.Role)
                .HasConversion<string>()
                .HasMaxLength(16);

            entity.Property(u => u.PasswordHash)
                .IsRequired()
                .HasMaxLength(256);

            entity.Property(u => u.SecurityStamp)
                .IsRequired()
                .HasMaxLength(64);

            entity.Property(u => u.EmailVerificationTokenHash)
                .HasMaxLength(128);

            entity.Property(u => u.PasswordResetTokenHash)
                .HasMaxLength(128);

            entity.Property(u => u.EncryptedTotpSecret)
                .HasMaxLength(512);

            entity.Property(u => u.PendingEncryptedTotpSecret)
                .HasMaxLength(512);

            entity.HasIndex(u => u.NormalizedEmail)
                .IsUnique();

            entity.HasIndex(u => u.FamilyId);

            entity.HasOne(u => u.Family)
                .WithMany(f => f.Users)
                .HasForeignKey(u => u.FamilyId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MfaRecoveryCode>(entity =>
        {
            entity.ToTable("mfa_recovery_codes");
            entity.HasKey(r => r.Id);

            entity.Property(r => r.CodeHash)
                .IsRequired()
                .HasMaxLength(128);

            entity.HasIndex(r => new { r.UserId, r.CodeHash })
                .IsUnique();

            entity.HasOne(r => r.User)
                .WithMany(u => u.RecoveryCodes)
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FamilyInvitation>(entity =>
        {
            entity.ToTable("family_invitations");
            entity.HasKey(i => i.Id);

            entity.Property(i => i.Email)
                .IsRequired()
                .HasMaxLength(254);

            entity.Property(i => i.NormalizedEmail)
                .IsRequired()
                .HasMaxLength(254);

            entity.Property(i => i.Role)
                .HasConversion<string>()
                .HasMaxLength(16);

            entity.Property(i => i.TokenHash)
                .IsRequired()
                .HasMaxLength(128);

            entity.HasIndex(i => i.TokenHash)
                .IsUnique();

            entity.HasIndex(i => new { i.FamilyId, i.NormalizedEmail });

            entity.HasOne(i => i.Family)
                .WithMany(f => f.Invitations)
                .HasForeignKey(i => i.FamilyId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(i => IsSystemScope || i.FamilyId == CurrentFamilyId);
        });

        modelBuilder.Entity<SecurityAuditEvent>(entity =>
        {
            entity.ToTable("security_audit_events");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.EventType)
                .IsRequired()
                .HasMaxLength(64);

            entity.Property(e => e.Detail)
                .HasMaxLength(400);

            entity.Property(e => e.IpAddress)
                .HasMaxLength(64);

            entity.HasIndex(e => new { e.FamilyId, e.CreatedAt });

            entity.HasQueryFilter(e => IsSystemScope || e.FamilyId == CurrentFamilyId);
        });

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

            // Tenant-scoped uniqueness so two families cannot probe each other's cards
            entity.HasIndex(m => new { m.FamilyId, m.CardNumberHash })
                .IsUnique();

            entity.HasIndex(m => new { m.FamilyId, m.DisplayName, m.LibrarySystem });

            entity.HasOne(m => m.Family)
                .WithMany(f => f.Members)
                .HasForeignKey(m => m.FamilyId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(m => IsSystemScope || m.FamilyId == CurrentFamilyId);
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
            entity.HasIndex(r => new { r.FamilyId, r.ReturnedOn, r.DueDate });
            entity.HasIndex(r => new { r.HouseholdMemberId, r.ExternalCheckoutId, r.ReturnedOn });
            entity.HasIndex(r => r.DueDate);
            entity.HasIndex(r => r.ReturnedOn);

            entity.HasOne(r => r.Family)
                .WithMany()
                .HasForeignKey(r => r.FamilyId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.HouseholdMember)
                .WithMany(m => m.Checkouts)
                .HasForeignKey(r => r.HouseholdMemberId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.CatalogItem)
                .WithMany(c => c.CheckoutRecords)
                .HasForeignKey(r => r.CatalogItemId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasQueryFilter(r => IsSystemScope || r.FamilyId == CurrentFamilyId);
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

            entity.HasIndex(h => new { h.FamilyId, h.IsActive, h.Status });
            entity.HasIndex(h => new { h.HouseholdMemberId, h.ExternalHoldId, h.IsActive });

            entity.HasOne(h => h.Family)
                .WithMany()
                .HasForeignKey(h => h.FamilyId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(h => h.HouseholdMember)
                .WithMany(m => m.Holds)
                .HasForeignKey(h => h.HouseholdMemberId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(h => h.CatalogItem)
                .WithMany()
                .HasForeignKey(h => h.CatalogItemId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasQueryFilter(h => IsSystemScope || h.FamilyId == CurrentFamilyId);
        });
    }
}
