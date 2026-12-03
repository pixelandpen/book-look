using BookLook.Domain.Enums;

namespace BookLook.Application.Abstractions;

public sealed record LibraryCredentials(
    LibrarySystem LibrarySystem,
    string FullName,
    string CardNumber,
    string Password);

public sealed record RemoteCheckoutItem(
    string ExternalCheckoutId,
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
    DateOnly? CheckedOutOn,
    DateOnly DueDate,
    int RenewalCount,
    int? MaxRenewals,
    bool HasHoldsByOthers,
    bool IsRenewable,
    string? RenewalBlockReason);

public sealed record RemoteHoldItem(
    string ExternalHoldId,
    string ExternalCatalogId,
    string Title,
    string? Author,
    MediaType MediaType,
    string? CoverImageUrl,
    string? CatalogUrl,
    HoldStatus Status,
    string? StatusText,
    string? PickupLocation,
    DateOnly? PickupByDate,
    int? QueuePosition,
    DateOnly? PlacedOn);

public sealed record RemoteAccountProfile(
    string? HomeLibrary,
    DateOnly? CardExpiresOn,
    decimal? FinesBalance);

public sealed record class LibraryCheckoutsFetched(
    IReadOnlyList<RemoteCheckoutItem> Items,
    DateTimeOffset FetchedAt,
    IReadOnlyList<RemoteHoldItem>? Holds = null,
    RemoteAccountProfile? Profile = null);

public sealed record class LibraryClientError(
    string Message,
    bool IsAuthenticationFailure = false);

/// <summary>
/// C# 15 union for remote library checkout fetch results.
/// </summary>
public union LibraryFetchResult(LibraryCheckoutsFetched, LibraryClientError);

public sealed record class LibraryItemRenewed(
    DateOnly NewDueDate,
    int? NewRenewalCount,
    string Message);

public sealed record class LibraryRenewalRejected(
    bool HasHoldsByOthers,
    bool IsPastDue,
    bool MaxRenewalsReached,
    string Reason);

/// <summary>
/// C# 15 union for remote library item renewal results.
/// </summary>
public union LibraryRenewResult(
    LibraryItemRenewed,
    LibraryRenewalRejected,
    LibraryClientError);

public interface ILibraryCatalogClient
{
    LibrarySystem LibrarySystem { get; }

    Task<LibraryFetchResult> FetchCheckoutsAsync(
        LibraryCredentials credentials,
        CancellationToken cancellationToken = default);

    Task<LibraryRenewResult> RenewItemAsync(
        LibraryCredentials credentials,
        string externalCheckoutId,
        CancellationToken cancellationToken = default);
}

public interface ILibraryCatalogClientFactory
{
    ILibraryCatalogClient GetClient(LibrarySystem librarySystem);
}
