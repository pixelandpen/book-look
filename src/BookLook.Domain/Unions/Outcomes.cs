using BookLook.Domain.Enums;

namespace BookLook.Domain.Unions;

// --- Renewal outcomes ---

public sealed record class RenewalSucceeded(
    Guid CheckoutId,
    string Title,
    DateOnly PreviousDueDate,
    DateOnly NewDueDate,
    int RenewalCount,
    string Message);

public sealed record class BlockedByHold(
    Guid CheckoutId,
    string Title,
    DateOnly DueDate,
    string Message);

public sealed record class PastDueNotRenewable(
    Guid CheckoutId,
    string Title,
    DateOnly DueDate,
    int DaysOverdue,
    string Message);

public sealed record class MaxRenewalsReached(
    Guid CheckoutId,
    string Title,
    int RenewalCount,
    int MaxRenewals,
    string Message);

public sealed record class AlreadyReturned(
    Guid CheckoutId,
    string Title,
    DateOnly ReturnedOn);

public sealed record class CheckoutNotFound(Guid CheckoutId);

public sealed record class LibraryOperationFailed(
    LibrarySystem LibrarySystem,
    string Message,
    bool IsAuthenticationFailure = false);

/// <summary>
/// C# 15 union type representing every possible outcome of attempting to renew a library item.
/// </summary>
public union RenewalOutcome(
    RenewalSucceeded,
    BlockedByHold,
    PastDueNotRenewable,
    MaxRenewalsReached,
    AlreadyReturned,
    CheckoutNotFound,
    LibraryOperationFailed)
{
    public bool IsSuccess => this is RenewalSucceeded;
}

// --- Feedback update outcomes ---

public sealed record class FeedbackUpdated(
    Guid CheckoutId,
    bool? WasReadOrUsed,
    int? Rating,
    string? Notes,
    DateTimeOffset UpdatedAt);

public sealed record class InvalidRatingForUnreadItem(string Message);

public sealed record class RatingOutOfRange(int AttemptedRating, string Message);

/// <summary>
/// C# 15 union type for recording whether an item was read/used and its 1..5 (or N/A) rating.
/// </summary>
public union FeedbackUpdateOutcome(
    FeedbackUpdated,
    InvalidRatingForUnreadItem,
    RatingOutOfRange,
    CheckoutNotFound);

// --- Sync outcomes ---

public sealed record class SyncSucceeded(
    Guid MemberId,
    string MemberName,
    LibrarySystem LibrarySystem,
    int ActiveCheckoutCount,
    int NewlyAddedCount,
    int MarkedReturnedCount,
    int AutoRenewedCount,
    DateTimeOffset SyncedAt);

public sealed record class MemberNotFound(Guid MemberId);

/// <summary>
/// C# 15 union type for syncing a household member's library account.
/// </summary>
public union SyncMemberOutcome(
    SyncSucceeded,
    MemberNotFound,
    LibraryOperationFailed);

// --- Member creation outcomes ---

public sealed record class MemberCreated(
    Guid MemberId,
    string DisplayName,
    LibrarySystem LibrarySystem,
    string MaskedCardNumber);

public sealed record class DuplicateCardOnLibrary(
    LibrarySystem LibrarySystem,
    string MaskedCardNumber);

/// <summary>
/// C# 15 union type for registering a household member's library card.
/// </summary>
public union CreateMemberOutcome(
    MemberCreated,
    DuplicateCardOnLibrary);
