using BookLook.Domain.Unions;
using BookLook.Domain.ValueObjects;

namespace BookLook.Domain.Entities;

/// <summary>
/// Represents a single borrowing period for a <see cref="CatalogItem"/> by a <see cref="HouseholdMember"/>,
/// including renewal eligibility, hold status, full checkout-to-return date range, and household review.
/// </summary>
public sealed class CheckoutRecord
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid FamilyId { get; set; }

    public Family Family { get; set; } = null!;

    public Guid HouseholdMemberId { get; set; }

    public HouseholdMember HouseholdMember { get; set; } = null!;

    public Guid CatalogItemId { get; set; }

    public CatalogItem CatalogItem { get; set; } = null!;

    /// <summary>Circulation / item checkout identifier used by the library for renewals.</summary>
    public required string ExternalCheckoutId { get; set; }

    /// <summary>Start of the checkout date range (when first observed or reported checked out).</summary>
    public DateOnly FirstCheckedOutOn { get; set; }

    /// <summary>Current due date reported by the library.</summary>
    public DateOnly DueDate { get; set; }

    /// <summary>End of the checkout date range (populated when the item is returned).</summary>
    public DateOnly? ReturnedOn { get; set; }

    public int RenewalCount { get; set; }

    public int? MaxRenewals { get; set; }

    /// <summary>True when another library patron has a hold on this item, blocking renewal.</summary>
    public bool HasHoldsByOthers { get; set; }

    /// <summary>Whether the library reports this item as currently renewable.</summary>
    public bool IsRenewable { get; set; } = true;

    public string? RenewalBlockReason { get; set; }

    public DateTimeOffset? LastRenewalAttemptAt { get; set; }

    public string? LastRenewalMessage { get; set; }

    public DateTimeOffset LastSyncedAt { get; set; }

    /// <summary>Household reading/usage status and rating (1..5 or N/A).</summary>
    public ReadingFeedback Feedback { get; set; } = new();

    public bool IsActive => ReturnedOn is null;

    public CheckoutUrgency EvaluateUrgency(
        DateOnly today,
        int almostDueThresholdDays = CheckoutUrgencyEvaluator.DefaultAlmostDueThresholdDays) =>
        CheckoutUrgencyEvaluator.Evaluate(FirstCheckedOutOn, DueDate, ReturnedOn, today, almostDueThresholdDays);

    /// <summary>
    /// Validates domain-level renewal eligibility before calling the remote library portal.
    /// Returns <c>null</c> when renewal may proceed, or a typed <see cref="RenewalOutcome"/> explaining why it cannot.
    /// </summary>
    public RenewalOutcome? CheckPreRenewalEligibility(DateOnly today)
    {
        var title = CatalogItem?.Title ?? "Library item";

        if (ReturnedOn is { } returned)
        {
            return new AlreadyReturned(Id, title, returned);
        }

        if (HasHoldsByOthers)
        {
            return new BlockedByHold(
                Id,
                title,
                DueDate,
                "Another patron has a hold on this item. It cannot be renewed and must be returned.");
        }

        if (DueDate < today)
        {
            var daysOverdue = today.DayNumber - DueDate.DayNumber;
            return new PastDueNotRenewable(
                Id,
                title,
                DueDate,
                daysOverdue,
                $"Item is {daysOverdue} {(daysOverdue == 1 ? "day" : "days")} past due and cannot be renewed.");
        }

        if (MaxRenewals is > 0 and var max && RenewalCount >= max)
        {
            return new MaxRenewalsReached(
                Id,
                title,
                RenewalCount,
                max,
                $"Maximum renewals ({max}) reached for this item.");
        }

        if (!IsRenewable && !string.IsNullOrWhiteSpace(RenewalBlockReason))
        {
            return new BlockedByHold(Id, title, DueDate, RenewalBlockReason);
        }

        return null;
    }

    public void ApplyRenewal(DateOnly newDueDate, int? newRenewalCount, DateTimeOffset now, string message)
    {
        DueDate = newDueDate;
        RenewalCount = newRenewalCount ?? RenewalCount + 1;
        LastRenewalAttemptAt = now;
        LastRenewalMessage = message;
        LastSyncedAt = now;

        if (MaxRenewals is > 0 and var max && RenewalCount >= max)
        {
            IsRenewable = false;
            RenewalBlockReason = $"Maximum renewals ({max}) reached.";
        }
    }

    public void RecordRenewalBlock(bool hasHoldsByOthers, string reason, DateTimeOffset now)
    {
        HasHoldsByOthers = HasHoldsByOthers || hasHoldsByOthers;
        IsRenewable = false;
        RenewalBlockReason = reason;
        LastRenewalAttemptAt = now;
        LastRenewalMessage = reason;
    }

    public void MarkReturned(DateOnly returnedOn, DateTimeOffset now)
    {
        ReturnedOn = returnedOn;
        IsRenewable = false;
        LastSyncedAt = now;
    }

    public FeedbackUpdateOutcome UpdateFeedback(
        bool? wasReadOrUsed,
        int? rating,
        string? notes,
        DateTimeOffset now)
    {
        if (wasReadOrUsed != true && rating is not null)
        {
            return new InvalidRatingForUnreadItem(
                "Rating must be N/A (empty) when the item was not read or used.");
        }

        if (rating is < 1 or > 5)
        {
            return new RatingOutOfRange(
                rating.Value,
                "Rating must be between 1 and 5 stars.");
        }

        Feedback.WasReadOrUsed = wasReadOrUsed;
        Feedback.Rating = wasReadOrUsed == true ? rating : null;
        Feedback.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Feedback.UpdatedAt = now;

        return new FeedbackUpdated(Id, Feedback.WasReadOrUsed, Feedback.Rating, Feedback.Notes, now);
    }
}
