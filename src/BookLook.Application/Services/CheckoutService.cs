using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BookLook.Application.Services;

public sealed class CheckoutService(
    IBookLookDbContext dbContext,
    ITenantContext tenantContext,
    ICredentialProtector credentialProtector,
    ILibraryCatalogClientFactory clientFactory,
    IDashboardCache dashboardCache,
    TimeProvider timeProvider,
    IOptions<BookLookOptions> options)
{
    public async Task<(DashboardResponse Dashboard, bool FromCache)> GetDashboardWithCacheStatusAsync(
        bool bypassCache = false,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();

        if (!bypassCache)
        {
            var cached = await dashboardCache.GetDashboardAsync(familyId, cancellationToken);
            if (cached is not null)
            {
                return (cached, true);
            }
        }

        var response = await BuildDashboardAsync(familyId, cancellationToken);
        await dashboardCache.SetDashboardAsync(familyId, response, cancellationToken);
        return (response, false);
    }

    public async Task<DashboardResponse> GetDashboardAsync(
        bool bypassCache = false,
        CancellationToken cancellationToken = default)
    {
        var (dashboard, _) = await GetDashboardWithCacheStatusAsync(bypassCache, cancellationToken);
        return dashboard;
    }

    private async Task<DashboardResponse> BuildDashboardAsync(Guid familyId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var threshold = await GetFamilyThresholdAsync(familyId, cancellationToken);

        var members = await dbContext.HouseholdMembers
            .AsNoTracking()
            .Where(m => m.FamilyId == familyId)
            .Include(m => m.Checkouts)
            .Include(m => m.Holds)
            .OrderBy(m => m.DisplayName)
            .ThenBy(m => m.LibrarySystem)
            .ToListAsync(cancellationToken);

        var activeHoldRecords = await dbContext.HoldRecords
            .AsNoTracking()
            .Where(h => h.FamilyId == familyId && h.IsActive)
            .Include(h => h.HouseholdMember)
            .Include(h => h.CatalogItem)
            .OrderBy(h => h.Status)
            .ThenBy(h => h.PickupByDate)
            .ThenBy(h => h.QueuePosition)
            .ToListAsync(cancellationToken);

        var allCheckouts = await dbContext.CheckoutRecords
            .AsNoTracking()
            .Where(c => c.FamilyId == familyId)
            .Include(c => c.HouseholdMember)
            .Include(c => c.CatalogItem)
            .OrderBy(c => c.DueDate)
            .ThenBy(c => c.CatalogItem.Title)
            .ToListAsync(cancellationToken);

        var familyCatalogItemIds = allCheckouts
            .Select(c => c.CatalogItemId)
            .Concat(activeHoldRecords.Select(h => h.CatalogItemId))
            .Distinct()
            .Count();

        List<CheckoutItemDto> overdueItems = [];
        List<CheckoutItemDto> almostDueItems = [];
        List<CheckoutItemDto> onTimeItems = [];
        List<CheckoutItemDto> returnedItems = [];

        var blockedByHold = 0;
        var renewableAlmostDue = 0;
        var readOrUsedCount = 0;
        List<int> ratings = [];

        foreach (var checkout in allCheckouts)
        {
            if (checkout.Feedback.WasReadOrUsed == true)
            {
                readOrUsedCount++;
                if (checkout.Feedback.Rating is { } rating)
                {
                    ratings.Add(rating);
                }
            }

            var dto = CheckoutMapper.ToDto(checkout, today, threshold);

            switch (checkout.EvaluateUrgency(today, threshold))
            {
                case Overdue:
                    overdueItems.Add(dto);
                    if (checkout.HasHoldsByOthers)
                    {
                        blockedByHold++;
                    }
                    break;

                case AlmostDue:
                    almostDueItems.Add(dto);
                    if (checkout.HasHoldsByOthers)
                    {
                        blockedByHold++;
                    }
                    else if (dto.CanRenewNow)
                    {
                        renewableAlmostDue++;
                    }
                    break;

                case OnTime:
                    onTimeItems.Add(dto);
                    if (checkout.HasHoldsByOthers)
                    {
                        blockedByHold++;
                    }
                    break;

                case Returned:
                    returnedItems.Add(dto);
                    break;
            }
        }

        var recentReturns = returnedItems
            .OrderByDescending(r => r.ReturnedOn)
            .ThenBy(r => r.Title)
            .Take(20)
            .ToList();

        var activeHoldDtos = activeHoldRecords.Select(CheckoutMapper.ToDto).ToList();
        var readyForPickupHolds = activeHoldDtos.Where(h => h.IsReadyForPickup).ToList();
        var totalFines = members.Sum(m => m.FinesBalance);

        var stats = new DashboardStatsDto(
            ActiveCheckouts: overdueItems.Count + almostDueItems.Count + onTimeItems.Count,
            OverdueCount: overdueItems.Count,
            AlmostDueCount: almostDueItems.Count,
            OnTimeCount: onTimeItems.Count,
            BlockedByHoldCount: blockedByHold,
            RenewableAlmostDueCount: renewableAlmostDue,
            ActiveHoldsCount: activeHoldDtos.Count,
            HoldsReadyForPickupCount: readyForPickupHolds.Count,
            TotalFinesBalance: totalFines,
            TotalCatalogItems: familyCatalogItemIds,
            ReturnedHistoryCount: returnedItems.Count,
            ReadOrUsedCount: readOrUsedCount,
            AverageHouseholdRating: ratings.Count > 0 ? Math.Round(ratings.Average(), 2) : null);

        var memberDtos = members
            .Select(m => CheckoutMapper.ToDto(m, today, threshold))
            .ToList();

        return new DashboardResponse(
            GeneratedAt: now,
            ReferenceDate: today,
            AlmostDueThresholdDays: threshold,
            UsingDemoProviders: options.Value.UseDemoProviders,
            Stats: stats,
            Members: memberDtos,
            ReadyForPickupHolds: readyForPickupHolds,
            ActiveHolds: activeHoldDtos,
            OverdueItems: overdueItems,
            AlmostDueItems: almostDueItems,
            OnTimeItems: onTimeItems,
            RecentReturns: recentReturns);
    }

    public async Task<IReadOnlyList<CheckoutItemDto>> GetCheckoutsAsync(
        string? status = null,
        LibrarySystem? librarySystem = null,
        Guid? memberId = null,
        bool? wasReadOrUsed = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var threshold = await GetFamilyThresholdAsync(familyId, cancellationToken);

        var query = dbContext.CheckoutRecords
            .AsNoTracking()
            .Where(c => c.FamilyId == familyId)
            .Include(c => c.HouseholdMember)
            .Include(c => c.CatalogItem)
            .AsQueryable();

        if (librarySystem is { } lib)
        {
            query = query.Where(c => c.CatalogItem.LibrarySystem == lib);
        }

        if (memberId is { } mId)
        {
            query = query.Where(c => c.HouseholdMemberId == mId);
        }

        if (wasReadOrUsed is { } read)
        {
            query = query.Where(c => c.Feedback.WasReadOrUsed == read);
        }

        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(c => c.ReturnedOn == null);
        }
        else if (string.Equals(status, "returned", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(c => c.ReturnedOn != null);
        }

        var records = await query
            .OrderByDescending(c => c.ReturnedOn == null)
            .ThenBy(c => c.DueDate)
            .ThenByDescending(c => c.ReturnedOn)
            .ToListAsync(cancellationToken);

        IEnumerable<CheckoutItemDto> dtos = records.Select(r => CheckoutMapper.ToDto(r, today, threshold));

        if (!string.IsNullOrWhiteSpace(status) &&
            !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(status, "active", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(status, "returned", StringComparison.OrdinalIgnoreCase))
        {
            dtos = dtos.Where(d => string.Equals(d.UrgencyStatus, status, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            dtos = dtos.Where(d =>
                d.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.Author?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                d.MemberDisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.Isbn?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return [.. dtos];
    }

    public async Task<IReadOnlyList<HoldItemDto>> GetHoldsAsync(
        LibrarySystem? librarySystem = null,
        bool? readyForPickupOnly = null,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();

        var query = dbContext.HoldRecords
            .AsNoTracking()
            .Where(h => h.FamilyId == familyId && h.IsActive)
            .Include(h => h.HouseholdMember)
            .Include(h => h.CatalogItem)
            .AsQueryable();

        if (librarySystem is { } lib)
        {
            query = query.Where(h => h.CatalogItem.LibrarySystem == lib);
        }

        if (readyForPickupOnly == true)
        {
            query = query.Where(h => h.Status == HoldStatus.ReadyForPickup);
        }

        var holds = await query
            .OrderBy(h => h.Status)
            .ThenBy(h => h.PickupByDate)
            .ThenBy(h => h.QueuePosition)
            .ToListAsync(cancellationToken);

        List<HoldItemDto> result = [with(capacity: holds.Count), .. holds.Select(CheckoutMapper.ToDto)];
        return result;
    }

    public async Task<IReadOnlyList<CatalogItemSummaryDto>> GetCatalogAsync(
        LibrarySystem? librarySystem = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();

        // Strictly scope catalogue entries and aggregated ratings to items borrowed or held by THIS family
        var checkoutCatalogIds = await dbContext.CheckoutRecords
            .AsNoTracking()
            .Where(r => r.FamilyId == familyId)
            .Select(r => r.CatalogItemId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var holdCatalogIds = await dbContext.HoldRecords
            .AsNoTracking()
            .Where(h => h.FamilyId == familyId)
            .Select(h => h.CatalogItemId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var familyCatalogIds = checkoutCatalogIds.Concat(holdCatalogIds).Distinct().ToList();
        if (familyCatalogIds.Count == 0)
        {
            return [];
        }

        var query = dbContext.CatalogItems
            .AsNoTracking()
            .Where(ci => familyCatalogIds.Contains(ci.Id))
            .Include(ci => ci.CheckoutRecords.Where(r => r.FamilyId == familyId))
            .AsQueryable();

        if (librarySystem is { } lib)
        {
            query = query.Where(ci => ci.LibrarySystem == lib);
        }

        var items = (await query
            .OrderBy(ci => ci.Title)
            .ToListAsync(cancellationToken))
            .OrderByDescending(ci => ci.LastSeenAt)
            .ThenBy(ci => ci.Title)
            .ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            items = items.Where(ci =>
                ci.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (ci.Author?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (ci.Isbn?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToList();
        }

        List<CatalogItemSummaryDto> result = [with(capacity: items.Count)];

        foreach (var ci in items)
        {
            var familyCheckouts = ci.CheckoutRecords.Where(r => r.FamilyId == familyId).ToList();

            var ratings = familyCheckouts
                .Where(r => r.Feedback.WasReadOrUsed == true && r.Feedback.Rating.HasValue)
                .Select(r => r.Feedback.Rating!.Value)
                .ToList();

            var latest = familyCheckouts
                .OrderByDescending(r => r.FirstCheckedOutOn)
                .FirstOrDefault();

            result.Add(new CatalogItemSummaryDto(
                Id: ci.Id,
                LibrarySystem: ci.LibrarySystem,
                LibraryShortCode: ci.LibrarySystem.ShortCode(),
                ExternalCatalogId: ci.ExternalCatalogId,
                Title: ci.Title,
                Author: ci.Author,
                MediaType: ci.MediaType,
                Isbn: ci.Isbn,
                CallNumber: ci.CallNumber,
                Publisher: ci.Publisher,
                PublicationYear: ci.PublicationYear,
                CoverImageUrl: ci.CoverImageUrl,
                CatalogUrl: CheckoutMapper.ResolveCatalogUrl(ci),
                TotalCheckouts: familyCheckouts.Count,
                IsCurrentlyCheckedOut: familyCheckouts.Any(r => r.ReturnedOn is null),
                LastCheckedOutOn: latest?.FirstCheckedOutOn,
                LastReturnedOn: latest?.ReturnedOn,
                AverageRating: ratings.Count > 0 ? Math.Round(ratings.Average(), 2) : null,
                ReadCount: familyCheckouts.Count(r => r.Feedback.WasReadOrUsed == true)));
        }

        return result;
    }

    public async Task<RenewalOutcome> RenewCheckoutAsync(
        Guid checkoutId,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var record = await dbContext.CheckoutRecords
            .Include(c => c.HouseholdMember)
            .Include(c => c.CatalogItem)
            .FirstOrDefaultAsync(c => c.Id == checkoutId && c.FamilyId == familyId, cancellationToken);

        if (record is null)
        {
            return new CheckoutNotFound(checkoutId);
        }

        var now = timeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        if (record.CheckPreRenewalEligibility(today) is { } blockedOutcome)
        {
            return blockedOutcome;
        }

        var credentials = new LibraryCredentials(
            record.HouseholdMember.LibrarySystem,
            credentialProtector.Unprotect(record.HouseholdMember.EncryptedFullName, MemberService.FullNamePurpose(familyId)),
            credentialProtector.Unprotect(record.HouseholdMember.EncryptedCardNumber, MemberService.CardNumberPurpose(familyId)),
            credentialProtector.Unprotect(record.HouseholdMember.EncryptedPassword, MemberService.PasswordPurpose(familyId)));

        var client = clientFactory.GetClient(record.HouseholdMember.LibrarySystem);
        var previousDueDate = record.DueDate;
        var remoteResult = await client.RenewItemAsync(credentials, record.ExternalCheckoutId, cancellationToken);

        RenewalOutcome outcome = remoteResult switch
        {
            LibraryItemRenewed renewed => HandleRenewalSuccess(record, previousDueDate, renewed, now),
            LibraryRenewalRejected rejected => HandleRenewalRejected(record, rejected, today, now),
            LibraryClientError err => HandleRenewalError(record, err, now)
        };

        await dbContext.SaveChangesAsync(cancellationToken);
        await dashboardCache.InvalidateAsync(familyId, cancellationToken);
        return outcome;
    }

    public async Task<BatchRenewalResponse> RenewAllAlmostDueAsync(
        LibrarySystem? librarySystem = null,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var threshold = await GetFamilyThresholdAsync(familyId, cancellationToken);

        var query = dbContext.CheckoutRecords
            .AsNoTracking()
            .Where(c => c.FamilyId == familyId && c.ReturnedOn == null)
            .Include(c => c.CatalogItem)
            .AsQueryable();

        if (librarySystem is { } lib)
        {
            query = query.Where(c => c.CatalogItem.LibrarySystem == lib);
        }

        var activeRecords = await query.ToListAsync(cancellationToken);

        var almostDueRecords = activeRecords
            .Where(c => c.EvaluateUrgency(today, threshold) is AlmostDue)
            .OrderBy(c => c.DueDate)
            .ToList();

        List<BatchRenewalItemDto> itemResults = [with(capacity: almostDueRecords.Count)];
        var renewedCount = 0;
        var blockedCount = 0;

        foreach (var candidate in almostDueRecords)
        {
            var outcome = await RenewCheckoutAsync(candidate.Id, cancellationToken);
            var itemResult = outcome switch
            {
                RenewalSucceeded ok => new BatchRenewalItemDto(ok.CheckoutId, ok.Title, "renewed", ok.Message, ok.NewDueDate),
                BlockedByHold hold => new BatchRenewalItemDto(hold.CheckoutId, hold.Title, "blocked_by_hold", hold.Message, null),
                PastDueNotRenewable pastDue => new BatchRenewalItemDto(pastDue.CheckoutId, pastDue.Title, "past_due", pastDue.Message, null),
                MaxRenewalsReached max => new BatchRenewalItemDto(max.CheckoutId, max.Title, "max_renewals", max.Message, null),
                AlreadyReturned returned => new BatchRenewalItemDto(returned.CheckoutId, returned.Title, "already_returned", "Already returned.", null),
                CheckoutNotFound notFound => new BatchRenewalItemDto(notFound.CheckoutId, candidate.CatalogItem.Title, "not_found", "Checkout not found.", null),
                LibraryOperationFailed failed => new BatchRenewalItemDto(candidate.Id, candidate.CatalogItem.Title, "error", failed.Message, null)
            };

            if (outcome is RenewalSucceeded)
            {
                renewedCount++;
            }
            else
            {
                blockedCount++;
            }

            itemResults.Add(itemResult);
        }

        return new BatchRenewalResponse(almostDueRecords.Count, renewedCount, blockedCount, itemResults);
    }

    public async Task<FeedbackUpdateOutcome> UpdateFeedbackAsync(
        Guid checkoutId,
        UpdateFeedbackRequest request,
        CancellationToken cancellationToken = default)
    {
        var familyId = tenantContext.RequireFamilyId();
        var record = await dbContext.CheckoutRecords
            .FirstOrDefaultAsync(c => c.Id == checkoutId && c.FamilyId == familyId, cancellationToken);

        if (record is null)
        {
            return new CheckoutNotFound(checkoutId);
        }

        var outcome = record.UpdateFeedback(
            request.WasReadOrUsed,
            request.Rating,
            request.Notes,
            timeProvider.GetUtcNow());

        if (outcome is FeedbackUpdated)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await dashboardCache.InvalidateAsync(familyId, cancellationToken);
        }

        return outcome;
    }

    private async Task<int> GetFamilyThresholdAsync(Guid familyId, CancellationToken cancellationToken)
    {
        var threshold = await dbContext.Families
            .AsNoTracking()
            .Where(f => f.Id == familyId)
            .Select(f => (int?)f.AlmostDueThresholdDays)
            .FirstOrDefaultAsync(cancellationToken);

        return threshold ?? options.Value.AlmostDueThresholdDays;
    }

    private static RenewalOutcome HandleRenewalSuccess(
        Domain.Entities.CheckoutRecord record,
        DateOnly previousDueDate,
        LibraryItemRenewed renewed,
        DateTimeOffset now)
    {
        record.ApplyRenewal(renewed.NewDueDate, renewed.NewRenewalCount, now, renewed.Message);
        return new RenewalSucceeded(
            record.Id,
            record.CatalogItem.Title,
            previousDueDate,
            record.DueDate,
            record.RenewalCount,
            renewed.Message);
    }

    private static RenewalOutcome HandleRenewalRejected(
        Domain.Entities.CheckoutRecord record,
        LibraryRenewalRejected rejected,
        DateOnly today,
        DateTimeOffset now)
    {
        record.RecordRenewalBlock(rejected.HasHoldsByOthers, rejected.Reason, now);

        if (rejected.HasHoldsByOthers)
        {
            return new BlockedByHold(record.Id, record.CatalogItem.Title, record.DueDate, rejected.Reason);
        }

        if (rejected.IsPastDue)
        {
            var daysOverdue = Math.Max(1, today.DayNumber - record.DueDate.DayNumber);
            return new PastDueNotRenewable(record.Id, record.CatalogItem.Title, record.DueDate, daysOverdue, rejected.Reason);
        }

        if (rejected.MaxRenewalsReached)
        {
            var max = record.MaxRenewals ?? record.RenewalCount;
            return new MaxRenewalsReached(record.Id, record.CatalogItem.Title, record.RenewalCount, max, rejected.Reason);
        }

        return new BlockedByHold(record.Id, record.CatalogItem.Title, record.DueDate, rejected.Reason);
    }

    private static RenewalOutcome HandleRenewalError(
        Domain.Entities.CheckoutRecord record,
        LibraryClientError err,
        DateTimeOffset now)
    {
        record.LastRenewalAttemptAt = now;
        record.LastRenewalMessage = err.Message;
        return new LibraryOperationFailed(record.CatalogItem.LibrarySystem, err.Message, err.IsAuthenticationFailure);
    }
}
