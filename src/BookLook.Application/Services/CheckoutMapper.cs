using BookLook.Application.Contracts;
using BookLook.Domain.Entities;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;

namespace BookLook.Application.Services;

public static class CheckoutMapper
{
    public static CheckoutItemDto ToDto(
        CheckoutRecord record,
        DateOnly today,
        int almostDueThresholdDays)
    {
        var urgency = record.EvaluateUrgency(today, almostDueThresholdDays);
        var daysUntilDue = record.ReturnedOn is null
            ? record.DueDate.DayNumber - today.DayNumber
            : (int?)null;

        var daysHeld = record.ReturnedOn is { } returned
            ? Math.Max(0, returned.DayNumber - record.FirstCheckedOutOn.DayNumber)
            : Math.Max(0, today.DayNumber - record.FirstCheckedOutOn.DayNumber);

        var canRenewNow = record.CheckPreRenewalEligibility(today) is null;
        var blockReason = record.RenewalBlockReason;
        if (!canRenewNow && string.IsNullOrWhiteSpace(blockReason))
        {
            blockReason = record.CheckPreRenewalEligibility(today) switch
            {
                BlockedByHold b => b.Message,
                PastDueNotRenewable p => p.Message,
                MaxRenewalsReached m => m.Message,
                AlreadyReturned => "Item has already been returned.",
                _ => null
            };
        }

        return new CheckoutItemDto(
            Id: record.Id,
            HouseholdMemberId: record.HouseholdMemberId,
            MemberDisplayName: record.HouseholdMember.DisplayName,
            CatalogItemId: record.CatalogItemId,
            LibrarySystem: record.CatalogItem.LibrarySystem,
            LibraryShortCode: record.CatalogItem.LibrarySystem.ShortCode(),
            ExternalCheckoutId: record.ExternalCheckoutId,
            ExternalCatalogId: record.CatalogItem.ExternalCatalogId,
            Title: record.CatalogItem.Title,
            Author: record.CatalogItem.Author,
            MediaType: record.CatalogItem.MediaType,
            Isbn: record.CatalogItem.Isbn,
            CallNumber: record.CatalogItem.CallNumber,
            CoverImageUrl: record.CatalogItem.CoverImageUrl,
            CatalogUrl: ResolveCatalogUrl(record.CatalogItem),
            FirstCheckedOutOn: record.FirstCheckedOutOn,
            DueDate: record.DueDate,
            ReturnedOn: record.ReturnedOn,
            DaysHeld: daysHeld,
            UrgencyStatus: urgency.ToStatusCode(),
            UrgencyLabel: urgency.ToDisplayLabel(),
            DaysUntilDue: daysUntilDue,
            RenewalCount: record.RenewalCount,
            MaxRenewals: record.MaxRenewals,
            HasHoldsByOthers: record.HasHoldsByOthers,
            CanRenewNow: canRenewNow,
            RenewalBlockReason: blockReason,
            LastRenewalAttemptAt: record.LastRenewalAttemptAt,
            LastRenewalMessage: record.LastRenewalMessage,
            WasReadOrUsed: record.Feedback.WasReadOrUsed,
            Rating: record.Feedback.Rating,
            FormattedRating: record.Feedback.FormattedRating,
            Notes: record.Feedback.Notes,
            FeedbackUpdatedAt: record.Feedback.UpdatedAt);
    }

    public static MemberDto ToDto(
        HouseholdMember member,
        DateOnly today,
        int almostDueThresholdDays)
    {
        var active = member.Checkouts.Where(c => c.ReturnedOn is null).ToList();
        var overdueCount = 0;
        var almostDueCount = 0;

        foreach (var checkout in active)
        {
            switch (checkout.EvaluateUrgency(today, almostDueThresholdDays))
            {
                case Overdue:
                    overdueCount++;
                    break;
                case AlmostDue:
                    almostDueCount++;
                    break;
                case OnTime:
                case Returned:
                    break;
            }
        }

        var activeHolds = member.Holds.Where(h => h.IsActive).ToList();
        var readyCount = activeHolds.Count(h => h.Status == HoldStatus.ReadyForPickup);

        return new MemberDto(
            Id: member.Id,
            DisplayName: member.DisplayName,
            LibrarySystem: member.LibrarySystem,
            LibraryShortCode: member.LibrarySystem.ShortCode(),
            LibraryName: member.LibrarySystem.DisplayName(),
            PortalUrl: member.LibrarySystem.PortalUrl(),
            MaskedCardNumber: member.MaskedCardNumber,
            AutoRenewAlmostDue: member.AutoRenewAlmostDue,
            IsActive: member.IsActive,
            CreatedAt: member.CreatedAt,
            LastSyncedAt: member.LastSyncedAt,
            LastSyncStatus: member.LastSyncStatus,
            LastSyncError: member.LastSyncError,
            HomeLibrary: member.HomeLibrary,
            CardExpiresOn: member.CardExpiresOn,
            FinesBalance: member.FinesBalance,
            ActiveCheckoutCount: active.Count,
            OverdueCount: overdueCount,
            AlmostDueCount: almostDueCount,
            ActiveHoldCount: activeHolds.Count,
            ReadyForPickupCount: readyCount);
    }

    public static HoldItemDto ToDto(HoldRecord hold)
    {
        var label = hold.Status switch
        {
            HoldStatus.ReadyForPickup => "Ready for Pickup",
            HoldStatus.InTransit => "In Transit",
            HoldStatus.Pending when hold.QueuePosition is > 0 => $"#{hold.QueuePosition} in queue",
            HoldStatus.Pending => "On Hold",
            HoldStatus.Suspended => "Paused",
            HoldStatus.Cancelled => "Cancelled",
            _ => hold.StatusText ?? "On Hold"
        };

        return new HoldItemDto(
            Id: hold.Id,
            HouseholdMemberId: hold.HouseholdMemberId,
            MemberDisplayName: hold.HouseholdMember.DisplayName,
            CatalogItemId: hold.CatalogItemId,
            LibrarySystem: hold.CatalogItem.LibrarySystem,
            LibraryShortCode: hold.CatalogItem.LibrarySystem.ShortCode(),
            ExternalHoldId: hold.ExternalHoldId,
            Title: hold.CatalogItem.Title,
            Author: hold.CatalogItem.Author,
            MediaType: hold.CatalogItem.MediaType,
            CatalogUrl: ResolveCatalogUrl(hold.CatalogItem),
            Status: hold.Status,
            StatusLabel: label,
            PickupLocation: hold.PickupLocation,
            PickupByDate: hold.PickupByDate,
            QueuePosition: hold.QueuePosition,
            PlacedOn: hold.PlacedOn,
            IsReadyForPickup: hold.Status == HoldStatus.ReadyForPickup);
    }

    /// <summary>
    /// Returns the stored deep-link URL when it points to a specific catalogue item or search,
    /// or builds a filtered Vega Discover search URL when only a bare portal homepage was stored.
    /// </summary>
    public static string ResolveCatalogUrl(CatalogItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.CatalogUrl) &&
            Uri.TryCreate(item.CatalogUrl, UriKind.Absolute, out var uri) &&
            !string.IsNullOrEmpty(uri.AbsolutePath.Trim('/')))
        {
            return item.CatalogUrl;
        }

        var baseHost = item.LibrarySystem == LibrarySystem.Kpl
            ? "https://kpl-kitch.ca.iiivega.com"
            : "https://wpl-kitch.ca.iiivega.com";

        return $"{baseHost}/search?query={Uri.EscapeDataString(item.Title)}&searchType=everything";
    }
}
