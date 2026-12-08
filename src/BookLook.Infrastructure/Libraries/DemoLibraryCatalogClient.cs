using System.Collections.Concurrent;
using BookLook.Application.Abstractions;
using BookLook.Domain.Enums;

namespace BookLook.Infrastructure.Libraries;

/// <summary>
/// Opt-in stateful simulator for Kitchener Public Library (KPL) and Waterloo Public Library (WPL)
/// used during local development, demos, and automated tests when <c>BookLook:UseDemoProviders=true</c>.
/// Contains zero real personal data.
/// </summary>
public sealed class DemoLibraryCatalogClient(
    LibrarySystem librarySystem,
    TimeProvider timeProvider) : ILibraryCatalogClient
{
    private readonly ConcurrentDictionary<string, List<DemoCheckoutState>> _accountStates = new(StringComparer.Ordinal);

    public LibrarySystem LibrarySystem => librarySystem;

    public Task<LibraryFetchResult> FetchCheckoutsAsync(
        LibraryCredentials credentials,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(credentials.Password, "invalid", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<LibraryFetchResult>(new LibraryClientError(
                $"Invalid {librarySystem.DisplayName()} credentials.",
                IsAuthenticationFailure: true));
        }

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var stateKey = $"{librarySystem}:{credentials.CardNumber.Trim()}";
        var list = _accountStates.GetOrAdd(stateKey, _ => BuildInitialItems(librarySystem, credentials.CardNumber, today));

        List<RemoteCheckoutItem> items;
        lock (list)
        {
            items = [with(capacity: list.Count), .. list.Select(s => s.ToRemoteItem())];
        }

        var holds = BuildDemoHolds(librarySystem, credentials.CardNumber, today);
        var profile = new RemoteAccountProfile(
            HomeLibrary: librarySystem == LibrarySystem.Kpl ? "Central Library" : "Main Library",
            CardExpiresOn: today.AddYears(1),
            FinesBalance: 0.00m);

        return Task.FromResult<LibraryFetchResult>(
            new LibraryCheckoutsFetched(items, timeProvider.GetUtcNow(), holds, profile));
    }

    public Task<LibraryRenewResult> RenewItemAsync(
        LibraryCredentials credentials,
        string externalCheckoutId,
        CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var stateKey = $"{librarySystem}:{credentials.CardNumber.Trim()}";
        var list = _accountStates.GetOrAdd(stateKey, _ => BuildInitialItems(librarySystem, credentials.CardNumber, today));

        lock (list)
        {
            var item = list.FirstOrDefault(i =>
                string.Equals(i.ExternalCheckoutId, externalCheckoutId, StringComparison.OrdinalIgnoreCase));

            if (item is null)
            {
                return Task.FromResult<LibraryRenewResult>(
                    new LibraryClientError($"Checkout '{externalCheckoutId}' was not found at {librarySystem.ShortCode()}."));
            }

            if (item.HasHoldsByOthers)
            {
                return Task.FromResult<LibraryRenewResult>(new LibraryRenewalRejected(
                    HasHoldsByOthers: true,
                    IsPastDue: false,
                    MaxRenewalsReached: false,
                    Reason: $"Cannot renew '{item.Title}' — another {librarySystem.ShortCode()} patron has placed a hold. Please return by {item.DueDate:yyyy-MM-dd}."));
            }

            if (item.DueDate < today)
            {
                return Task.FromResult<LibraryRenewResult>(new LibraryRenewalRejected(
                    HasHoldsByOthers: false,
                    IsPastDue: true,
                    MaxRenewalsReached: false,
                    Reason: $"Cannot renew '{item.Title}' because it is past due."));
            }

            if (item.MaxRenewals is { } max && item.RenewalCount >= max)
            {
                return Task.FromResult<LibraryRenewResult>(new LibraryRenewalRejected(
                    HasHoldsByOthers: false,
                    IsPastDue: false,
                    MaxRenewalsReached: true,
                    Reason: $"Renewal limit ({max}) reached for '{item.Title}'."));
            }

            item.DueDate = item.DueDate.AddDays(21);
            item.RenewalCount++;
            item.IsRenewable = item.MaxRenewals is null || item.RenewalCount < item.MaxRenewals;

            return Task.FromResult<LibraryRenewResult>(new LibraryItemRenewed(
                item.DueDate,
                item.RenewalCount,
                $"Renewed at {librarySystem.ShortCode()}! New due date: {item.DueDate:MMM d, yyyy}."));
        }
    }

    private static List<DemoCheckoutState> BuildInitialItems(
        LibrarySystem system,
        string cardNumber,
        DateOnly today)
    {
        var suffix = cardNumber.Length >= 4 ? cardNumber[^4..] : cardNumber;

        return system == LibrarySystem.Kpl
            ?
            [
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"kpl-{suffix}-101",
                    ExternalCatalogId = "kpl-bib-90101",
                    Title = "Project Hail Mary",
                    Author = "Andy Weir",
                    MediaType = MediaType.Book,
                    Isbn = "9780593135204",
                    CallNumber = "FIC WEI",
                    Publisher = "Ballantine Books",
                    PublicationYear = 2021,
                    CatalogUrl = "https://kpl-kitch.ca.iiivega.com/search/card?id=73662cad-a912-572c-842f-0edd442d4497&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-19),
                    DueDate = today.AddDays(2), // Almost due & renewable!
                    RenewalCount = 0,
                    MaxRenewals = 3,
                    HasHoldsByOthers = false,
                    IsRenewable = true
                },
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"kpl-{suffix}-102",
                    ExternalCatalogId = "kpl-bib-90102",
                    Title = "The Anxious Generation",
                    Author = "Jonathan Haidt",
                    MediaType = MediaType.Book,
                    Isbn = "9780593655030",
                    CallNumber = "305.23 HAI",
                    Publisher = "Penguin Press",
                    PublicationYear = 2024,
                    CatalogUrl = "https://kpl-kitch.ca.iiivega.com/search/card?id=006985e4-4c43-580f-a738-a7c6b6904366&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-20),
                    DueDate = today.AddDays(1), // Almost due, BLOCKED by hold!
                    RenewalCount = 0,
                    MaxRenewals = 3,
                    HasHoldsByOthers = true,
                    IsRenewable = false,
                    RenewalBlockReason = "4 patrons waiting on hold — must be returned."
                },
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"kpl-{suffix}-103",
                    ExternalCatalogId = "kpl-bib-90103",
                    Title = "Carcassonne (Board Game)",
                    Author = "Klaus-Jürgen Wrede",
                    MediaType = MediaType.BoardGame,
                    CallNumber = "GAME CAR",
                    Publisher = "Z-Man Games",
                    PublicationYear = 2014,
                    CatalogUrl = "https://kpl-kitch.ca.iiivega.com/search/card?id=7b8b689c-343a-56c7-a83f-fe97ee07f74c&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-23),
                    DueDate = today.AddDays(-2), // Past due!
                    RenewalCount = 1,
                    MaxRenewals = 2,
                    HasHoldsByOthers = false,
                    IsRenewable = false,
                    RenewalBlockReason = "Item is past due and cannot be renewed."
                },
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"kpl-{suffix}-104",
                    ExternalCatalogId = "kpl-bib-90104",
                    Title = "The Pragmatic Programmer",
                    Author = "David Thomas & Andrew Hunt",
                    MediaType = MediaType.Book,
                    Isbn = "9780135957059",
                    CallNumber = "005.1 THO",
                    Publisher = "Addison-Wesley",
                    PublicationYear = 2020,
                    CatalogUrl = "https://kpl-kitch.ca.iiivega.com/search/card?id=49244f55-c900-59d6-b1d1-a2e2aac5bdf3&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-6),
                    DueDate = today.AddDays(15), // On time
                    RenewalCount = 0,
                    MaxRenewals = 3,
                    HasHoldsByOthers = false,
                    IsRenewable = true
                }
            ]
            :
            [
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"wpl-{suffix}-201",
                    ExternalCatalogId = "wpl-bib-80201",
                    Title = "Dune: Part Two",
                    Author = "Denis Villeneuve",
                    MediaType = MediaType.Dvd,
                    CallNumber = "DVD SCI-FI DUN",
                    Publisher = "Warner Bros.",
                    PublicationYear = 2024,
                    CatalogUrl = "https://wpl-kitch.ca.iiivega.com/search/card?id=74474912-8be1-4454-8749-128be1b4548f&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-6),
                    DueDate = today.AddDays(1), // Almost due & renewable!
                    RenewalCount = 0,
                    MaxRenewals = 2,
                    HasHoldsByOthers = false,
                    IsRenewable = true
                },
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"wpl-{suffix}-202",
                    ExternalCatalogId = "wpl-bib-80202",
                    Title = "Atomic Habits",
                    Author = "James Clear",
                    MediaType = MediaType.Book,
                    Isbn = "9780735211292",
                    CallNumber = "158.1 CLE",
                    Publisher = "Avery",
                    PublicationYear = 2018,
                    CatalogUrl = "https://wpl-kitch.ca.iiivega.com/search/card?id=31a841f5-f466-5bd3-97e6-996a4cc6cae6&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-21),
                    DueDate = today, // Due today & blocked by hold!
                    RenewalCount = 1,
                    MaxRenewals = 3,
                    HasHoldsByOthers = true,
                    IsRenewable = false,
                    RenewalBlockReason = "Another WPL patron has a hold on this item."
                },
                new DemoCheckoutState
                {
                    ExternalCheckoutId = $"wpl-{suffix}-203",
                    ExternalCatalogId = "wpl-bib-80203",
                    Title = "The Wild Robot",
                    Author = "Peter Brown",
                    MediaType = MediaType.Book,
                    Isbn = "9780316381994",
                    CallNumber = "J FIC BRO",
                    Publisher = "Little, Brown Books",
                    PublicationYear = 2016,
                    CatalogUrl = "https://wpl-kitch.ca.iiivega.com/search/card?id=7ea05b94-a94e-5b68-8f94-8ba105f48944&entityType=FormatGroup",
                    CheckedOutOn = today.AddDays(-5),
                    DueDate = today.AddDays(16), // On time
                    RenewalCount = 0,
                    MaxRenewals = 3,
                    HasHoldsByOthers = false,
                    IsRenewable = true
                }
            ];
    }

    private static IReadOnlyList<RemoteHoldItem> BuildDemoHolds(
        LibrarySystem system,
        string cardNumber,
        DateOnly today)
    {
        var suffix = cardNumber.Length >= 4 ? cardNumber[^4..] : cardNumber;

        return system == LibrarySystem.Kpl
            ?
            [
                new RemoteHoldItem(
                    ExternalHoldId: $"kpl-hold-{suffix}-1",
                    ExternalCatalogId: "kpl-bib-90501",
                    Title: "The Ministry of Time",
                    Author: "Kaliane Bradley",
                    MediaType: MediaType.Book,
                    CoverImageUrl: null,
                    CatalogUrl: "https://kpl-kitch.ca.iiivega.com/search/card?id=f99686f3-bffa-53fa-a52c-0e5f732539f3&entityType=FormatGroup",
                    Status: HoldStatus.ReadyForPickup,
                    StatusText: "Ready for pickup",
                    PickupLocation: "Central Library",
                    PickupByDate: today.AddDays(5),
                    QueuePosition: null,
                    PlacedOn: today.AddDays(-18)),
                new RemoteHoldItem(
                    ExternalHoldId: $"kpl-hold-{suffix}-2",
                    ExternalCatalogId: "kpl-bib-90502",
                    Title: "Intermezzo",
                    Author: "Sally Rooney",
                    MediaType: MediaType.Book,
                    CoverImageUrl: null,
                    CatalogUrl: "https://kpl-kitch.ca.iiivega.com/search/card?id=18aabbaf-9ae0-5113-8607-47d072d4e62e&entityType=FormatGroup",
                    Status: HoldStatus.Pending,
                    StatusText: "3 of 12 copies in queue",
                    PickupLocation: "Central Library",
                    PickupByDate: null,
                    QueuePosition: 3,
                    PlacedOn: today.AddDays(-9))
            ]
            :
            [
                new RemoteHoldItem(
                    ExternalHoldId: $"wpl-hold-{suffix}-1",
                    ExternalCatalogId: "wpl-bib-80501",
                    Title: "James",
                    Author: "Percival Everett",
                    MediaType: MediaType.Audiobook,
                    CoverImageUrl: null,
                    CatalogUrl: "https://wpl-kitch.ca.iiivega.com/search/card?id=e1dc26e4-a4b8-502f-8af1-e4aeb68ce6b9&entityType=FormatGroup",
                    Status: HoldStatus.InTransit,
                    StatusText: "In transit to pickup branch",
                    PickupLocation: "Main Library",
                    PickupByDate: null,
                    QueuePosition: 1,
                    PlacedOn: today.AddDays(-12))
            ];
    }

    private sealed class DemoCheckoutState
    {
        public required string ExternalCheckoutId { get; init; }
        public required string ExternalCatalogId { get; init; }
        public required string Title { get; init; }
        public string? Author { get; init; }
        public MediaType MediaType { get; init; }
        public string? Isbn { get; init; }
        public string? CallNumber { get; init; }
        public string? Publisher { get; init; }
        public int? PublicationYear { get; init; }
        public string? CatalogUrl { get; init; }
        public DateOnly CheckedOutOn { get; init; }
        public DateOnly DueDate { get; set; }
        public int RenewalCount { get; set; }
        public int? MaxRenewals { get; init; }
        public bool HasHoldsByOthers { get; init; }
        public bool IsRenewable { get; set; }
        public string? RenewalBlockReason { get; init; }

        public RemoteCheckoutItem ToRemoteItem() => new(
            ExternalCheckoutId,
            ExternalCatalogId,
            Title,
            Author,
            MediaType,
            Isbn,
            CallNumber,
            Publisher,
            PublicationYear,
            CoverImageUrl: null,
            CatalogUrl,
            CheckedOutOn,
            DueDate,
            RenewalCount,
            MaxRenewals,
            HasHoldsByOthers,
            IsRenewable,
            RenewalBlockReason);
    }
}
