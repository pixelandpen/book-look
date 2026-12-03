using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using BookLook.Domain.Enums;

namespace BookLook.Application.Contracts;

public sealed record CheckoutItemDto(
    Guid Id,
    Guid HouseholdMemberId,
    string MemberDisplayName,
    Guid CatalogItemId,
    LibrarySystem LibrarySystem,
    string LibraryShortCode,
    string ExternalCheckoutId,
    string ExternalCatalogId,
    string Title,
    string? Author,
    MediaType MediaType,
    string? Isbn,
    string? CallNumber,
    string? CoverImageUrl,
    string? CatalogUrl,
    DateOnly FirstCheckedOutOn,
    DateOnly DueDate,
    DateOnly? ReturnedOn,
    int? DaysHeld,
    string UrgencyStatus,
    string UrgencyLabel,
    int? DaysUntilDue,
    int RenewalCount,
    int? MaxRenewals,
    bool HasHoldsByOthers,
    bool CanRenewNow,
    string? RenewalBlockReason,
    DateTimeOffset? LastRenewalAttemptAt,
    string? LastRenewalMessage,
    bool? WasReadOrUsed,
    int? Rating,
    string FormattedRating,
    string? Notes,
    DateTimeOffset? FeedbackUpdatedAt);

public sealed class UpdateFeedbackRequest : IAsyncValidatableObject
{
    public bool? WasReadOrUsed { get; init; }

    [Range(1, 5, ErrorMessage = "Rating must be between 1 and 5.")]
    public int? Rating { get; init; }

    [StringLength(500, ErrorMessage = "Notes cannot exceed 500 characters.")]
    public string? Notes { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new InvalidOperationException("Use ValidateAsync for UpdateFeedbackRequest.");

    public async IAsyncEnumerable<ValidationResult> ValidateAsync(
        ValidationContext validationContext,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;

        if (WasReadOrUsed != true && Rating is not null)
        {
            yield return new ValidationResult(
                "Rating must be N/A (empty) when the item was not read or used.",
                [nameof(Rating)]);
        }
    }
}

public sealed record CatalogItemSummaryDto(
    Guid Id,
    LibrarySystem LibrarySystem,
    string LibraryShortCode,
    string ExternalCatalogId,
    string Title,
    string? Author,
    MediaType MediaType,
    string? Isbn,
    string? CallNumber,
    string? Publisher,
    int? PublicationYear,
    string? CoverImageUrl,
    string? CatalogUrl,
    int TotalCheckouts,
    bool IsCurrentlyCheckedOut,
    DateOnly? LastCheckedOutOn,
    DateOnly? LastReturnedOn,
    double? AverageRating,
    int ReadCount);

public sealed record HoldItemDto(
    Guid Id,
    Guid HouseholdMemberId,
    string MemberDisplayName,
    Guid CatalogItemId,
    LibrarySystem LibrarySystem,
    string LibraryShortCode,
    string ExternalHoldId,
    string Title,
    string? Author,
    MediaType MediaType,
    string? CatalogUrl,
    HoldStatus Status,
    string StatusLabel,
    string? PickupLocation,
    DateOnly? PickupByDate,
    int? QueuePosition,
    DateOnly? PlacedOn,
    bool IsReadyForPickup);

public sealed record DashboardStatsDto(
    int ActiveCheckouts,
    int OverdueCount,
    int AlmostDueCount,
    int OnTimeCount,
    int BlockedByHoldCount,
    int RenewableAlmostDueCount,
    int ActiveHoldsCount,
    int HoldsReadyForPickupCount,
    decimal TotalFinesBalance,
    int TotalCatalogItems,
    int ReturnedHistoryCount,
    int ReadOrUsedCount,
    double? AverageHouseholdRating);

public sealed record DashboardResponse(
    DateTimeOffset GeneratedAt,
    DateOnly ReferenceDate,
    int AlmostDueThresholdDays,
    bool UsingDemoProviders,
    DashboardStatsDto Stats,
    IReadOnlyList<MemberDto> Members,
    IReadOnlyList<HoldItemDto> ReadyForPickupHolds,
    IReadOnlyList<HoldItemDto> ActiveHolds,
    IReadOnlyList<CheckoutItemDto> OverdueItems,
    IReadOnlyList<CheckoutItemDto> AlmostDueItems,
    IReadOnlyList<CheckoutItemDto> OnTimeItems,
    IReadOnlyList<CheckoutItemDto> RecentReturns);

public sealed record BatchRenewalItemDto(
    Guid CheckoutId,
    string Title,
    string Outcome,
    string Message,
    DateOnly? NewDueDate);

public sealed record BatchRenewalResponse(
    int AttemptedCount,
    int RenewedCount,
    int BlockedOrSkippedCount,
    IReadOnlyList<BatchRenewalItemDto> Results);

public sealed record SyncAllResponse(
    int TotalMembers,
    int SucceededCount,
    int FailedCount,
    IReadOnlyList<SyncMemberResultDto> Results);

public sealed record SyncMemberResultDto(
    Guid MemberId,
    string MemberName,
    string LibraryShortCode,
    bool Succeeded,
    int ActiveCheckoutCount,
    int NewlyAddedCount,
    int MarkedReturnedCount,
    int AutoRenewedCount,
    string? ErrorMessage);

/// <summary>
/// C# 15 extension indexer on DashboardResponse for looking up a household member summary by name.
/// </summary>
public static class DashboardExtensions
{
    extension(DashboardResponse dashboard)
    {
        public MemberDto? this[string memberDisplayName] =>
            dashboard.Members.FirstOrDefault(m =>
                string.Equals(m.DisplayName, memberDisplayName, StringComparison.OrdinalIgnoreCase));
    }
}
