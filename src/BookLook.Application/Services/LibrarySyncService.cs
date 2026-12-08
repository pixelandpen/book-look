using System.Diagnostics;
using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using BookLook.Domain.Entities;
using BookLook.Domain.Enums;
using BookLook.Domain.Extensions;
using BookLook.Domain.Unions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BookLook.Application.Services;

public sealed class LibrarySyncService(
    IBookLookDbContext dbContext,
    ITenantContext tenantContext,
    ICredentialProtector credentialProtector,
    ILibraryCatalogClientFactory clientFactory,
    IDashboardCache dashboardCache,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options,
    ILogger<LibrarySyncService> logger)
{
    public static readonly ActivitySource ActivitySource = new("BookLook.LibrarySync");

    public async Task<SyncAllResponse> SyncAllActiveMembersAsync(CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();

        var memberIds = await dbContext.HouseholdMembers
            .AsNoTracking()
            .Where(m => m.FamilyId == familyId && m.IsActive)
            .OrderBy(m => m.DisplayName)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);

        List<SyncMemberResultDto> results = [with(capacity: memberIds.Count)];
        var succeeded = 0;
        var failed = 0;

        foreach (var memberId in memberIds)
        {
            var outcome = await SyncMemberAsync(memberId, cancellationToken);

            switch (outcome)
            {
                case SyncSucceeded ok:
                    succeeded++;
                    results.Add(new SyncMemberResultDto(
                        ok.MemberId,
                        ok.MemberName,
                        ok.LibrarySystem.ShortCode(),
                        true,
                        ok.ActiveCheckoutCount,
                        ok.NewlyAddedCount,
                        ok.MarkedReturnedCount,
                        ok.AutoRenewedCount,
                        null));
                    break;

                case LibraryOperationFailed err:
                    failed++;
                    var member = await dbContext.HouseholdMembers
                        .AsNoTracking()
                        .FirstOrDefaultAsync(m => m.Id == memberId && m.FamilyId == familyId, cancellationToken);
                    results.Add(new SyncMemberResultDto(
                        memberId,
                        member?.DisplayName ?? "Unknown",
                        err.LibrarySystem.ShortCode(),
                        false,
                        0,
                        0,
                        0,
                        0,
                        err.Message));
                    break;

                case MemberNotFound:
                    failed++;
                    break;
            }
        }

        return new SyncAllResponse(memberIds.Count, succeeded, failed, results);
    }

    public async Task<SyncMemberOutcome> SyncMemberAsync(
        Guid memberId,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();

        using var activity = ActivitySource.StartActivity("SyncMemberAccount");
        activity?.SetTag("booklook.family_id", familyId.ToString());
        activity?.SetTag("booklook.member_id", memberId.ToString());

        var member = await dbContext.HouseholdMembers
            .Include(m => m.Checkouts)
            .ThenInclude(c => c.CatalogItem)
            .Include(m => m.Holds)
            .ThenInclude(h => h.CatalogItem)
            .FirstOrDefaultAsync(m => m.Id == memberId && m.FamilyId == familyId, cancellationToken);

        if (member is null)
        {
            return new MemberNotFound(memberId);
        }

        activity?.SetTag("booklook.library_system", member.LibrarySystem.ShortCode());

        var credentials = new LibraryCredentials(
            member.LibrarySystem,
            credentialProtector.Unprotect(member.EncryptedFullName, MemberService.FullNamePurpose(familyId)),
            credentialProtector.Unprotect(member.EncryptedCardNumber, MemberService.CardNumberPurpose(familyId)),
            credentialProtector.Unprotect(member.EncryptedPassword, MemberService.PasswordPurpose(familyId)));

        var client = clientFactory.GetClient(member.LibrarySystem);
        var fetchResult = await client.FetchCheckoutsAsync(credentials, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        return fetchResult switch
        {
            LibraryClientError error => await RecordSyncFailureAsync(member, error, now, cancellationToken),
            LibraryCheckoutsFetched fetched => await ReconcileCheckoutsAsync(
                member,
                credentials,
                client,
                fetched,
                now,
                today,
                cancellationToken)
        };
    }

    private async Task<SyncMemberOutcome> RecordSyncFailureAsync(
        HouseholdMember member,
        LibraryClientError error,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        member.LastSyncedAt = now;
        member.LastSyncStatus = error.IsAuthenticationFailure ? "AuthFailed" : "Failed";
        member.LastSyncError = error.Message;
        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(member.FamilyId, cancellationToken);

        logger.LogWarning(
            "Sync failed for member {MemberId} in family {FamilyId} ({Library}): {Error}",
            member.Id,
            member.FamilyId,
            member.LibrarySystem.ShortCode(),
            error.Message);

        return new LibraryOperationFailed(member.LibrarySystem, error.Message, error.IsAuthenticationFailure);
    }

    private async Task<SyncMemberOutcome> ReconcileCheckoutsAsync(
        HouseholdMember member,
        LibraryCredentials credentials,
        ILibraryCatalogClient client,
        LibraryCheckoutsFetched fetched,
        DateTimeOffset now,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var remoteItems = fetched.Items;
        var remoteHolds = fetched.Holds ?? [];

        if (fetched.Profile is { } profile)
        {
            member.HomeLibrary = profile.HomeLibrary ?? member.HomeLibrary;
            member.CardExpiresOn = profile.CardExpiresOn ?? member.CardExpiresOn;
            if (profile.FinesBalance is { } fines)
            {
                member.FinesBalance = fines;
            }
        }

        var activeExisting = member.Checkouts.Where(c => c.ReturnedOn is null).ToList();
        var remoteCatalogIds = remoteItems
            .Select(r => r.ExternalCatalogId)
            .Concat(remoteHolds.Select(h => h.ExternalCatalogId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var existingCatalogItems = await dbContext.CatalogItems
            .Where(ci => ci.LibrarySystem == member.LibrarySystem && remoteCatalogIds.Contains(ci.ExternalCatalogId))
            .ToDictionaryAsync(ci => ci.ExternalCatalogId, StringComparer.OrdinalIgnoreCase, cancellationToken);

        HashSet<string> seenCheckoutIds = [with(StringComparer.OrdinalIgnoreCase)];
        var newlyAdded = 0;

        foreach (var remote in remoteItems)
        {
            seenCheckoutIds.Add(remote.ExternalCheckoutId);

            if (!existingCatalogItems.TryGetValue(remote.ExternalCatalogId, out var catalogItem))
            {
                catalogItem = new CatalogItem
                {
                    LibrarySystem = member.LibrarySystem,
                    ExternalCatalogId = remote.ExternalCatalogId,
                    Title = remote.Title,
                    Author = remote.Author,
                    MediaType = remote.MediaType,
                    Isbn = remote.Isbn,
                    CallNumber = remote.CallNumber,
                    Publisher = remote.Publisher,
                    PublicationYear = remote.PublicationYear,
                    CoverImageUrl = remote.CoverImageUrl,
                    CatalogUrl = remote.CatalogUrl,
                    FirstSeenAt = now,
                    LastSeenAt = now
                };

                dbContext.CatalogItems.Add(catalogItem);
                existingCatalogItems[remote.ExternalCatalogId] = catalogItem;
            }
            else
            {
                catalogItem.Title = remote.Title;
                catalogItem.Author = remote.Author ?? catalogItem.Author;
                catalogItem.MediaType = remote.MediaType;
                catalogItem.Isbn = remote.Isbn ?? catalogItem.Isbn;
                catalogItem.CallNumber = remote.CallNumber ?? catalogItem.CallNumber;
                catalogItem.Publisher = remote.Publisher ?? catalogItem.Publisher;
                catalogItem.PublicationYear = remote.PublicationYear ?? catalogItem.PublicationYear;
                catalogItem.CoverImageUrl = remote.CoverImageUrl ?? catalogItem.CoverImageUrl;
                catalogItem.CatalogUrl = remote.CatalogUrl ?? catalogItem.CatalogUrl;
                catalogItem.LastSeenAt = now;
            }

            // C# 15 extension indexer lookup on activeExisting
            var existingRecord = activeExisting[remote.ExternalCheckoutId];

            if (existingRecord is null)
            {
                var record = new CheckoutRecord
                {
                    FamilyId = member.FamilyId,
                    HouseholdMemberId = member.Id,
                    HouseholdMember = member,
                    CatalogItemId = catalogItem.Id,
                    CatalogItem = catalogItem,
                    ExternalCheckoutId = remote.ExternalCheckoutId,
                    FirstCheckedOutOn = remote.CheckedOutOn ?? today,
                    DueDate = remote.DueDate,
                    RenewalCount = remote.RenewalCount,
                    MaxRenewals = remote.MaxRenewals,
                    HasHoldsByOthers = remote.HasHoldsByOthers,
                    IsRenewable = remote.IsRenewable && !remote.HasHoldsByOthers,
                    RenewalBlockReason = remote.HasHoldsByOthers
                        ? remote.RenewalBlockReason ?? "Another patron has a hold on this item."
                        : remote.RenewalBlockReason,
                    LastSyncedAt = now
                };

                member.Checkouts.Add(record);
                dbContext.CheckoutRecords.Add(record);
                newlyAdded++;
            }
            else
            {
                if (remote.CheckedOutOn is { } reportedCheckoutDate)
                {
                    existingRecord.FirstCheckedOutOn = reportedCheckoutDate;
                }

                existingRecord.DueDate = remote.DueDate;
                existingRecord.RenewalCount = Math.Max(existingRecord.RenewalCount, remote.RenewalCount);
                existingRecord.MaxRenewals = remote.MaxRenewals is > 0 ? remote.MaxRenewals : null;
                existingRecord.HasHoldsByOthers = remote.HasHoldsByOthers;
                existingRecord.IsRenewable = remote.IsRenewable && !remote.HasHoldsByOthers;
                existingRecord.RenewalBlockReason = remote.HasHoldsByOthers
                    ? remote.RenewalBlockReason ?? "Another patron has a hold on this item."
                    : remote.RenewalBlockReason;
                existingRecord.LastSyncedAt = now;
            }
        }

        // Any previously active checkout that is no longer checked out at the library is now returned!
        var markedReturned = 0;
        foreach (var existing in activeExisting)
        {
            if (!seenCheckoutIds.Contains(existing.ExternalCheckoutId))
            {
                existing.MarkReturned(today, now);
                markedReturned++;
            }
        }

        // Optional auto-renewal for eligible almost-due items when enabled on the household member profile.
        var autoRenewed = 0;
        if (member.AutoRenewAlmostDue)
        {
            var threshold = await dbContext.Families
                .AsNoTracking()
                .Where(f => f.Id == member.FamilyId)
                .Select(f => (int?)f.AlmostDueThresholdDays)
                .FirstOrDefaultAsync(cancellationToken) ?? options.Value.AlmostDueThresholdDays;

            var candidates = member.Checkouts
                .Where(c => c.ReturnedOn is null)
                .Where(c => c.EvaluateUrgency(today, threshold) is AlmostDue)
                .Where(c => c.CheckPreRenewalEligibility(today) is null)
                .ToList();

            foreach (var candidate in candidates)
            {
                var renewResult = await client.RenewItemAsync(credentials, candidate.ExternalCheckoutId, cancellationToken);
                switch (renewResult)
                {
                    case LibraryItemRenewed renewed:
                        candidate.ApplyRenewal(renewed.NewDueDate, renewed.NewRenewalCount, now, renewed.Message);
                        autoRenewed++;
                        break;

                    case LibraryRenewalRejected rejected:
                        candidate.RecordRenewalBlock(rejected.HasHoldsByOthers, rejected.Reason, now);
                        break;

                    case LibraryClientError err:
                        candidate.LastRenewalAttemptAt = now;
                        candidate.LastRenewalMessage = err.Message;
                        break;
                }
            }
        }

        // Reconcile patron holds (including Ready for Pickup status)
        if (fetched.Holds is not null)
        {
            HashSet<string> seenHoldIds = [with(StringComparer.OrdinalIgnoreCase)];
            var activeExistingHolds = member.Holds.Where(h => h.IsActive).ToList();

            foreach (var remoteHold in remoteHolds)
            {
                seenHoldIds.Add(remoteHold.ExternalHoldId);

                if (!existingCatalogItems.TryGetValue(remoteHold.ExternalCatalogId, out var holdCatalogItem))
                {
                    holdCatalogItem = new CatalogItem
                    {
                        LibrarySystem = member.LibrarySystem,
                        ExternalCatalogId = remoteHold.ExternalCatalogId,
                        Title = remoteHold.Title,
                        Author = remoteHold.Author,
                        MediaType = remoteHold.MediaType,
                        CoverImageUrl = remoteHold.CoverImageUrl,
                        CatalogUrl = remoteHold.CatalogUrl,
                        FirstSeenAt = now,
                        LastSeenAt = now
                    };
                    dbContext.CatalogItems.Add(holdCatalogItem);
                    existingCatalogItems[remoteHold.ExternalCatalogId] = holdCatalogItem;
                }
                else
                {
                    holdCatalogItem.Author = remoteHold.Author ?? holdCatalogItem.Author;
                    holdCatalogItem.CoverImageUrl = remoteHold.CoverImageUrl ?? holdCatalogItem.CoverImageUrl;
                    holdCatalogItem.CatalogUrl = remoteHold.CatalogUrl ?? holdCatalogItem.CatalogUrl;
                    holdCatalogItem.LastSeenAt = now;
                }

                var existingHold = activeExistingHolds.FirstOrDefault(h =>
                    string.Equals(h.ExternalHoldId, remoteHold.ExternalHoldId, StringComparison.OrdinalIgnoreCase));

                if (existingHold is null)
                {
                    var hold = new HoldRecord
                    {
                        FamilyId = member.FamilyId,
                        HouseholdMemberId = member.Id,
                        HouseholdMember = member,
                        CatalogItemId = holdCatalogItem.Id,
                        CatalogItem = holdCatalogItem,
                        ExternalHoldId = remoteHold.ExternalHoldId,
                        Status = remoteHold.Status,
                        StatusText = remoteHold.StatusText,
                        PickupLocation = remoteHold.PickupLocation,
                        PickupByDate = remoteHold.PickupByDate,
                        QueuePosition = remoteHold.QueuePosition,
                        PlacedOn = remoteHold.PlacedOn,
                        IsActive = true,
                        LastSyncedAt = now
                    };
                    member.Holds.Add(hold);
                    dbContext.HoldRecords.Add(hold);
                }
                else
                {
                    existingHold.Status = remoteHold.Status;
                    existingHold.StatusText = remoteHold.StatusText;
                    existingHold.PickupLocation = remoteHold.PickupLocation;
                    existingHold.PickupByDate = remoteHold.PickupByDate;
                    existingHold.QueuePosition = remoteHold.QueuePosition;
                    existingHold.PlacedOn = remoteHold.PlacedOn ?? existingHold.PlacedOn;
                    existingHold.LastSyncedAt = now;
                }
            }

            foreach (var oldHold in activeExistingHolds)
            {
                if (!seenHoldIds.Contains(oldHold.ExternalHoldId))
                {
                    oldHold.IsActive = false;
                    oldHold.LastSyncedAt = now;
                }
            }
        }

        member.LastSyncedAt = now;
        member.LastSyncStatus = "Succeeded";
        member.LastSyncError = null;

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(member.FamilyId, cancellationToken);

        return new SyncSucceeded(
            member.Id,
            member.DisplayName,
            member.LibrarySystem,
            remoteItems.Count,
            newlyAdded,
            markedReturned,
            autoRenewed,
            now);
    }
}
