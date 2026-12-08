using BookLook.Application.Services;
using BookLook.Domain.Entities;
using BookLook.Domain.Enums;
using BookLook.Domain.Extensions;
using BookLook.Domain.Unions;

namespace BookLook.UnitTests;

public sealed class CheckoutDomainRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 3);
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

    private static CheckoutRecord CreateCheckout(
        DateOnly dueDate,
        bool hasHolds = false,
        int renewals = 0,
        int? maxRenewals = 3,
        DateOnly? returnedOn = null) => new()
    {
        ExternalCheckoutId = "chk-100",
        FirstCheckedOutOn = Today.AddDays(-18),
        DueDate = dueDate,
        ReturnedOn = returnedOn,
        RenewalCount = renewals,
        MaxRenewals = maxRenewals,
        HasHoldsByOthers = hasHolds,
        IsRenewable = !hasHolds,
        CatalogItem = new CatalogItem
        {
            LibrarySystem = LibrarySystem.Kpl,
            ExternalCatalogId = "bib-100",
            Title = "Test Book",
            FirstSeenAt = Now,
            LastSeenAt = Now
        }
    };

    [Fact]
    public void CheckPreRenewalEligibility_ReturnsNull_WhenEligibleAlmostDue()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(2));
        Assert.Null(checkout.CheckPreRenewalEligibility(Today));
    }

    [Fact]
    public void CheckPreRenewalEligibility_ReturnsBlockedByHold_WhenAnotherPatronHasHold()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(2), hasHolds: true);
        var outcome = checkout.CheckPreRenewalEligibility(Today);

        Assert.NotNull(outcome);
        var blocked = Assert.IsType<BlockedByHold>(outcome.Value.Value);
        Assert.Contains("hold", blocked.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CheckPreRenewalEligibility_ReturnsPastDueNotRenewable_WhenPastDue()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(-2));
        var outcome = checkout.CheckPreRenewalEligibility(Today);

        Assert.NotNull(outcome);
        var pastDue = Assert.IsType<PastDueNotRenewable>(outcome.Value.Value);
        Assert.Equal(2, pastDue.DaysOverdue);
    }

    [Fact]
    public void CheckPreRenewalEligibility_ReturnsMaxRenewalsReached_WhenAtLimit()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(2), renewals: 3, maxRenewals: 3);
        var outcome = checkout.CheckPreRenewalEligibility(Today);

        Assert.NotNull(outcome);
        Assert.IsType<MaxRenewalsReached>(outcome.Value.Value);
    }

    [Fact]
    public void CheckPreRenewalEligibility_ReturnsAlreadyReturned_WhenReturned()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(2), returnedOn: Today.AddDays(-1));
        var outcome = checkout.CheckPreRenewalEligibility(Today);

        Assert.NotNull(outcome);
        Assert.IsType<AlreadyReturned>(outcome.Value.Value);
    }

    [Fact]
    public void UpdateFeedback_AllowsRating_WhenItemWasReadOrUsed()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(5));
        var outcome = checkout.UpdateFeedback(wasReadOrUsed: true, rating: 5, notes: "Fantastic read!", Now);

        var updated = Assert.IsType<FeedbackUpdated>(outcome.Value);
        Assert.True(updated.WasReadOrUsed);
        Assert.Equal(5, updated.Rating);
        Assert.Equal("5/5", checkout.Feedback.FormattedRating);
    }

    [Fact]
    public void UpdateFeedback_RejectsRating_WhenItemWasNotReadOrUsed()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(5));
        var outcome = checkout.UpdateFeedback(wasReadOrUsed: false, rating: 4, notes: null, Now);

        Assert.IsType<InvalidRatingForUnreadItem>(outcome.Value);
    }

    [Fact]
    public void UpdateFeedback_SetsNaFormatting_WhenNotReadOrUsedWithNullRating()
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(5));
        var outcome = checkout.UpdateFeedback(wasReadOrUsed: false, rating: null, notes: "Ran out of time", Now);

        Assert.IsType<FeedbackUpdated>(outcome.Value);
        Assert.False(checkout.Feedback.WasReadOrUsed);
        Assert.Null(checkout.Feedback.Rating);
        Assert.Equal("N/A", checkout.Feedback.FormattedRating);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void UpdateFeedback_RejectsOutOfRangeRatings(int invalidRating)
    {
        var checkout = CreateCheckout(dueDate: Today.AddDays(5));
        var outcome = checkout.UpdateFeedback(wasReadOrUsed: true, rating: invalidRating, notes: null, Now);

        Assert.IsType<RatingOutOfRange>(outcome.Value);
    }

    [Fact]
    public void ExtensionIndexer_FindsCheckoutByExternalIdCaseInsensitively()
    {
        IReadOnlyList<CheckoutRecord> list =
        [
            CreateCheckout(Today.AddDays(5))
        ];

        var found = list["CHK-100"];
        Assert.NotNull(found);
        Assert.Contains("chk-100", list.ExternalCheckoutIds);
    }

    [Fact]
    public void ResolveCatalogUrl_FallsBackToFilteredSearchForBareHomepage_AndPreservesDeepLinks()
    {
        var bareHomepageItem = new CatalogItem
        {
            LibrarySystem = LibrarySystem.Kpl,
            ExternalCatalogId = "bib-1",
            Title = "Project Hail Mary",
            CatalogUrl = "https://kpl-kitch.ca.iiivega.com",
            FirstSeenAt = Now,
            LastSeenAt = Now
        };

        var fallbackUrl = CheckoutMapper.ResolveCatalogUrl(bareHomepageItem);
        Assert.Equal(
            "https://kpl-kitch.ca.iiivega.com/search?query=Project%20Hail%20Mary&searchType=everything",
            fallbackUrl);

        var deepLinkItem = new CatalogItem
        {
            LibrarySystem = LibrarySystem.Wpl,
            ExternalCatalogId = "bib-2",
            Title = "Dune: Part Two",
            CatalogUrl = "https://wpl-kitch.ca.iiivega.com/search/card?id=74474912-8be1-4454-8749-128be1b4548f&entityType=FormatGroup",
            FirstSeenAt = Now,
            LastSeenAt = Now
        };

        Assert.Equal(deepLinkItem.CatalogUrl, CheckoutMapper.ResolveCatalogUrl(deepLinkItem));
    }
}
