using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using BookLook.Application.Services;
using BookLook.Domain.Entities;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;
using BookLook.Infrastructure.Persistence;
using BookLook.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BookLook.UnitTests;

public sealed class LibrarySyncServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BookLookDbContext _dbContext;
    private readonly TenantContext _tenantContext;
    private readonly AesGcmCredentialProtector _protector;
    private readonly FakeTimeProvider _timeProvider;
    private readonly NoOpDashboardCache _cache = new();

    public LibrarySyncServiceTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var familyId = Guid.CreateVersion7();
        _tenantContext = TenantContext.ForFamily(familyId);

        var dbOptions = new DbContextOptionsBuilder<BookLookDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new BookLookDbContext(dbOptions, _tenantContext);
        _dbContext.Database.EnsureCreated();
        _dbContext.Families.Add(new Family
        {
            Id = familyId,
            Name = "Test Family",
            AlmostDueThresholdDays = 3,
            CreatedAt = new DateTimeOffset(2026, 12, 3, 14, 0, 0, TimeSpan.Zero)
        });
        _dbContext.SaveChanges();

        _protector = AesGcmCredentialProtector.FromMasterKey(Enumerable.Repeat((byte)7, 32).ToArray());
        _timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 14, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task SyncMemberAsync_TracksReturnsAndAutoRenewsEligibleAlmostDueOnly()
    {
        var today = new DateOnly(2026, 12, 3);
        var fakeClient = new StubLibraryClient(
        [
            new RemoteCheckoutItem(
                "chk-eligible", "bib-1", "Eligible Almost Due", "Author A", MediaType.Book,
                "9780000000001", "FIC A", "Pub", 2024, null, null,
                today.AddDays(-19), today.AddDays(2), 0, 3, HasHoldsByOthers: false, IsRenewable: true, null),
            new RemoteCheckoutItem(
                "chk-hold", "bib-2", "Hold Blocked Book", "Author B", MediaType.Book,
                "9780000000002", "FIC B", "Pub", 2024, null, null,
                today.AddDays(-20), today.AddDays(1), 0, 3, HasHoldsByOthers: true, IsRenewable: false, "Hold by another patron"),
            new RemoteCheckoutItem(
                "chk-return-me", "bib-3", "Will Be Returned", "Author C", MediaType.Dvd,
                null, "DVD C", "Studio", 2023, null, null,
                today.AddDays(-10), today.AddDays(11), 0, 2, HasHoldsByOthers: false, IsRenewable: true, null)
        ]);

        var opts = Options.Create(new BookLookOptions { AlmostDueThresholdDays = 3 });
        var memberService = new MemberService(_dbContext, _tenantContext, _protector, _cache, _timeProvider, opts);
        var syncService = new LibrarySyncService(
            _dbContext,
            _tenantContext,
            _protector,
            new SingleClientFactory(fakeClient),
            _cache,
            _timeProvider,
            opts,
            NullLogger<LibrarySyncService>.Instance);

        var created = await memberService.CreateMemberAsync(new CreateMemberRequest
        {
            DisplayName = "Alex",
            FullName = "Alex Taylor",
            LibrarySystem = LibrarySystem.Kpl,
            CardNumber = "29123 0001 11122",
            Password = "pin-value",
            AutoRenewAlmostDue = true
        });
        var member = Assert.IsType<MemberCreated>(created.Value);

        // First sync: adds 3 items, auto-renews only the 1 eligible almost-due item (skips hold-blocked!)
        var firstSync = await syncService.SyncMemberAsync(member.MemberId);
        var ok1 = Assert.IsType<SyncSucceeded>(firstSync.Value);
        Assert.Equal(3, ok1.ActiveCheckoutCount);
        Assert.Equal(3, ok1.NewlyAddedCount);
        Assert.Equal(0, ok1.MarkedReturnedCount);
        Assert.Equal(1, ok1.AutoRenewedCount);
        Assert.Equal(["chk-eligible"], fakeClient.RenewedIds);

        // Advance 2 days and simulate "chk-return-me" being returned at the library
        _timeProvider.Advance(TimeSpan.FromDays(2));
        fakeClient.Items = fakeClient.Items.Where(i => i.ExternalCheckoutId != "chk-return-me").ToList();

        var secondSync = await syncService.SyncMemberAsync(member.MemberId);
        var ok2 = Assert.IsType<SyncSucceeded>(secondSync.Value);
        Assert.Equal(2, ok2.ActiveCheckoutCount);
        Assert.Equal(1, ok2.MarkedReturnedCount);

        var returnedRecord = await _dbContext.CheckoutRecords
            .Include(r => r.CatalogItem)
            .SingleAsync(r => r.ExternalCheckoutId == "chk-return-me");

        Assert.Equal(today.AddDays(-10), returnedRecord.FirstCheckedOutOn);
        Assert.Equal(today.AddDays(2), returnedRecord.ReturnedOn);
        Assert.Equal(3, await _dbContext.CatalogItems.CountAsync());
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class NoOpDashboardCache : IDashboardCache
    {
        public Task<DashboardResponse?> GetDashboardAsync(Guid familyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<DashboardResponse?>(null);

        public Task SetDashboardAsync(Guid familyId, DashboardResponse dashboard, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task InvalidateAsync(Guid familyId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class SingleClientFactory(ILibraryCatalogClient client) : ILibraryCatalogClientFactory
    {
        public ILibraryCatalogClient GetClient(LibrarySystem librarySystem) => client;
    }

    private sealed class StubLibraryClient(List<RemoteCheckoutItem> items) : ILibraryCatalogClient
    {
        public LibrarySystem LibrarySystem => LibrarySystem.Kpl;
        public List<RemoteCheckoutItem> Items { get; set; } = items;
        public List<string> RenewedIds { get; } = [];

        public Task<LibraryFetchResult> FetchCheckoutsAsync(
            LibraryCredentials credentials,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<LibraryFetchResult>(new LibraryCheckoutsFetched(Items, DateTimeOffset.UtcNow));

        public Task<LibraryRenewResult> RenewItemAsync(
            LibraryCredentials credentials,
            string externalCheckoutId,
            CancellationToken cancellationToken = default)
        {
            RenewedIds.Add(externalCheckoutId);
            var item = Items.Single(i => i.ExternalCheckoutId == externalCheckoutId);
            var newDue = item.DueDate.AddDays(21);
            return Task.FromResult<LibraryRenewResult>(new LibraryItemRenewed(newDue, item.RenewalCount + 1, "Renewed"));
        }
    }
}
