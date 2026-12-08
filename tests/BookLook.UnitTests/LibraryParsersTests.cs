using BookLook.Application.Abstractions;
using BookLook.Domain.Enums;
using BookLook.Infrastructure.Libraries;

namespace BookLook.UnitTests;

public sealed class LibraryParsersTests
{
    private static readonly DateOnly Today = new(2026, 12, 3);

    [Fact]
    public async Task BuildCasFormSubmissionAsync_PopulatesFullNameNoSpaceCardPinAndHiddenTokens()
    {
        const string casHtml = """
        <html>
          <body>
            <h1>Login to My Account</h1>
            <form method="post" action="/iii/cas/login?service=https%3A%2F%2Fauth.ca.iiivega.com%2Fauth%2Frealms%2Fkitch%2Fbroker%2Fcas%2Fendpoint">
              <input type="hidden" name="lt" value="LT-12345-TEST-TOKEN" />
              <input type="hidden" name="_eventId" value="submit" />
              <label for="name">First and Last Name:</label>
              <input id="name" name="name" type="text" />
              <label for="code">Library card number (no spaces):</label>
              <input id="code" name="code" type="text" />
              <label for="pin">Personal Identification Number (PIN):</label>
              <input id="pin" name="pin" type="password" />
              <button type="submit">Submit</button>
            </form>
          </body>
        </html>
        """;

        var creds = new LibraryCredentials(LibrarySystem.Kpl, "Jordan Smith", "29123 0004 5678", "4321");
        var submission = await VegaCasCatalogClient.BuildCasFormSubmissionAsync(
            casHtml,
            new Uri("https://books.kpl.org/iii/cas/login"),
            creds);

        Assert.NotNull(submission);
        Assert.Equal("books.kpl.org", submission.ActionUri.Host);
        Assert.Equal("LT-12345-TEST-TOKEN", submission.Fields["lt"]);
        Assert.Equal("submit", submission.Fields["_eventId"]);
        Assert.Equal("Jordan Smith", submission.Fields["name"]);
        Assert.Equal("2912300045678", submission.Fields["code"]);
        Assert.Equal("4321", submission.Fields["pin"]);
    }

    [Fact]
    public void ParseVegaCheckoutsJson_ExtractsItemsAndHoldStatus()
    {
        const string json = """
        {
          "checkouts": [
            {
              "checkoutId": "chk-1",
              "bibId": "bib-42",
              "title": "Project Hail Mary",
              "author": "Andy Weir",
              "format": "Book",
              "isbn": "9780593135204",
              "checkedOutDate": "2026-11-15",
              "dueDate": "2026-12-05",
              "renewalCount": 1,
              "maxRenewals": 3,
              "holdCount": 0,
              "canRenew": true
            },
            {
              "checkoutId": "chk-2",
              "bibId": "bib-99",
              "title": "Popular Mystery",
              "author": "Jane Doe",
              "format": "Audiobook",
              "dueDate": "2026-12-04",
              "holdCount": 3,
              "statusMessage": "Cannot renew - holds on item"
            }
          ]
        }
        """;

        var items = VegaCasCatalogClient.ParseVegaCheckoutsJson(json, "https://kpl-kitch.ca.iiivega.com", Today);

        Assert.Equal(2, items.Count);

        Assert.Equal("Project Hail Mary", items[0].Title);
        Assert.Equal(MediaType.Book, items[0].MediaType);
        Assert.Equal(new DateOnly(2026, 11, 15), items[0].CheckedOutOn);
        Assert.Equal(new DateOnly(2026, 12, 5), items[0].DueDate);
        Assert.False(items[0].HasHoldsByOthers);
        Assert.True(items[0].IsRenewable);

        Assert.Equal("Popular Mystery", items[1].Title);
        Assert.Equal(MediaType.Audiobook, items[1].MediaType);
        Assert.True(items[1].HasHoldsByOthers);
        Assert.False(items[1].IsRenewable);
    }

    [Fact]
    public void ParseVegaCheckoutsJson_ParsesCheckOutDateCamelCaseAndIgnoresZeroMaxRenewals()
    {
        const string json = """
        [
          {
            "id": "vega-chk-99",
            "recordId": "bib-777",
            "resource": {
              "id": "res-777",
              "type": "FormatGroup",
              "title": "Half Baked Harvest Quick & Cozy",
              "materialType": "Book"
            },
            "checkOutDate": "2026-11-14T15:30:00Z",
            "dueDate": "2026-12-05T23:59:59Z",
            "renewalCount": 1,
            "maxRenewals": 0
          }
        ]
        """;

        var items = VegaCasCatalogClient.ParseVegaCheckoutsJson(json, "https://kpl-kitch.ca.iiivega.com", Today);
        var item = Assert.Single(items);

        Assert.Equal("Half Baked Harvest Quick & Cozy", item.Title);
        Assert.Equal(new DateOnly(2026, 11, 14), item.CheckedOutOn);
        Assert.Equal(new DateOnly(2026, 12, 5), item.DueDate);
        Assert.Equal(1, item.RenewalCount);
        Assert.Null(item.MaxRenewals);
        Assert.True(item.IsRenewable);
        Assert.Equal("https://kpl-kitch.ca.iiivega.com/search/card?id=res-777&entityType=FormatGroup", item.CatalogUrl);
    }

    [Fact]
    public void ParseFormatGroupMetadataJson_ExtractsAuthorIsbnCallNumberPublisherAndYear()
    {
        const string json = """
        {
          "id": "2735c529-f419-5e75-b228-0d20ad8532c1",
          "entityType": "FormatGroup",
          "title": "So long, and thanks for all the fish",
          "publicationDate": "2006-2016",
          "primaryAgent": {
            "id": "a40b2529-f96c-11eb-9127-ff7a944de92d",
            "label": "Adams, Douglas, 1952-2001"
          },
          "coverUrl": {
            "medium": "https://secure.syndetics.com/index.aspx?isbn=1509808353/mc.gif"
          },
          "materialTabs": [
            {
              "name": "Book",
              "identifiedBy": {
                "isbn": ["1509808353", "9781509808359"]
              },
              "editions": [
                {
                  "callNumber": "FIC Adams",
                  "publisher": "London : Pan Books, 2016",
                  "publicationDate": "2016"
                }
              ]
            }
          ]
        }
        """;

        var meta = VegaCasCatalogClient.ParseFormatGroupMetadataJson(json);

        Assert.NotNull(meta);
        Assert.Equal("Adams, Douglas", meta.Author);
        Assert.Equal("9781509808359", meta.Isbn);
        Assert.Equal("FIC Adams", meta.CallNumber);
        Assert.Equal("London : Pan Books, 2016", meta.Publisher);
        Assert.Equal(2006, meta.PublicationYear);
        Assert.Equal("https://secure.syndetics.com/index.aspx?isbn=1509808353/mc.gif", meta.CoverImageUrl);
        Assert.Equal(MediaType.Book, meta.MediaType);
    }

    [Fact]
    public void ParseVegaHoldsAndProfileJson_ExtractsReadyForPickupAndAccountSummary()
    {
        const string holdsJson = """
        {
          "holds": [
            {
              "holdId": "h-1",
              "bibId": "bib-501",
              "title": "The Ministry of Time",
              "author": "Kaliane Bradley",
              "format": "Book",
              "status": "Ready for pickup",
              "pickupLocation": "Central Library",
              "pickupByDate": "2026-12-08",
              "placedDate": "2026-11-12"
            },
            {
              "holdId": "h-2",
              "bibId": "bib-502",
              "title": "James",
              "author": "Percival Everett",
              "format": "Audiobook",
              "status": "In transit",
              "pickupLocation": "Main Library",
              "queuePosition": 1
            }
          ]
        }
        """;

        var holds = VegaCasCatalogClient.ParseVegaHoldsJson(holdsJson, "https://wpl-kitch.ca.iiivega.com");
        Assert.Equal(2, holds.Count);
        Assert.Equal(HoldStatus.ReadyForPickup, holds[0].Status);
        Assert.Equal("Central Library", holds[0].PickupLocation);
        Assert.Equal(new DateOnly(2026, 12, 8), holds[0].PickupByDate);
        Assert.Equal(HoldStatus.InTransit, holds[1].Status);

        var profile = VegaCasCatalogClient.ParseVegaProfileJson(
            """{"homeLibrary":"Central Library","expirationDate":"11/19/2027","fines":"$0.00"}""");
        Assert.Equal("Central Library", profile.HomeLibrary);
        Assert.Equal(new DateOnly(2027, 11, 19), profile.CardExpiresOn);
        Assert.Equal(0.00m, profile.FinesBalance);
    }

    [Fact]
    public void ParseVegaHoldsJson_RecognizesSierraSingleLetterReadyForPickupCodesIncludingBibHoldB()
    {
        // Real Vega Discover / III Sierra wire format: top-level array with single-letter status codes
        // "b" = BibReadyToPickUp, "i" = ItemReadyToPickUp, "j" = VolumeReadyToPickUp,
        // "r" = OverdriveItemReadyToBorrow, "t" = InTransit, "0" = Waiting
        const string sierraHoldsJson = """
        [
          {
            "id": "hold-b",
            "resource": { "id": "fg-1", "type": "FormatGroup", "title": "Bib Hold Ready" },
            "status": "b",
            "location": "Main Library",
            "expirationDate": "2026-12-15T23:59:59Z",
            "frozen": false
          },
          {
            "id": "hold-i",
            "resource": { "id": "fg-2", "type": "FormatGroup", "title": "Item Hold Ready" },
            "status": "i",
            "location": "Eastside Branch",
            "expirationDate": "2026-12-14T23:59:59Z",
            "frozen": false
          },
          {
            "id": "hold-r",
            "resource": { "id": "fg-3", "type": "FormatGroup", "title": "OverDrive Ready" },
            "status": "r",
            "allowedActions": ["getIt"],
            "frozen": false
          },
          {
            "id": "hold-t",
            "resource": { "id": "fg-4", "type": "FormatGroup", "title": "In Transit Book" },
            "status": "t",
            "frozen": false
          },
          {
            "id": "hold-0",
            "resource": { "id": "fg-5", "type": "FormatGroup", "title": "Waiting Book" },
            "status": "0",
            "priority": 4,
            "frozen": false
          }
        ]
        """;

        var holds = VegaCasCatalogClient.ParseVegaHoldsJson(sierraHoldsJson, "https://wpl-kitch.ca.iiivega.com");

        Assert.Equal(5, holds.Count);
        Assert.Equal(HoldStatus.ReadyForPickup, holds[0].Status);
        Assert.Equal(new DateOnly(2026, 12, 15), holds[0].PickupByDate);
        Assert.Equal(HoldStatus.ReadyForPickup, holds[1].Status);
        Assert.Equal(HoldStatus.ReadyForPickup, holds[2].Status);
        Assert.Equal(HoldStatus.InTransit, holds[3].Status);
        Assert.Equal(HoldStatus.Pending, holds[4].Status);
        Assert.Equal(4, holds[4].QueuePosition);
    }

    [Fact]
    public void ParseRenewalResponseJson_HandlesSuccessAndHoldRejection()
    {
        var success = VegaCasCatalogClient.ParseRenewalResponseJson(
            """{"success":true,"newDueDate":"2026-12-26","renewalCount":2,"message":"Renewed!"}""",
            isHttpSuccess: true);
        var renewed = Assert.IsType<LibraryItemRenewed>(success.Value);
        Assert.Equal(new DateOnly(2026, 12, 26), renewed.NewDueDate);
        Assert.Equal(2, renewed.NewRenewalCount);

        var rejected = VegaCasCatalogClient.ParseRenewalResponseJson(
            """{"success":false,"message":"Cannot renew - item is on hold for another patron."}""",
            isHttpSuccess: false);
        var hold = Assert.IsType<LibraryRenewalRejected>(rejected.Value);
        Assert.True(hold.HasHoldsByOthers);
    }
}
