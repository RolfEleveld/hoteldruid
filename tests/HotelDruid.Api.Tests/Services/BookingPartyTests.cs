using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HotelDruid.Api.Tests.Services;

public sealed class BookingPartyTests : IAsyncLifetime
{
    private string _root = null!;
    private FileKeyValueStore _store = null!;
    private BillingService _billing = null!;
    private FinancialPostingService _posting = null!;
    private readonly DateTime _now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "billing-parties-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _store = new FileKeyValueStore(_root, NullLogger<FileKeyValueStore>.Instance);
        var config = new SystemConfigurationStore(_store);
        var ledger = new LedgerRepository(_root, NullLogger<LedgerRepository>.Instance);
        var index = new BookingLedgerIndexRepository(_root, NullLogger<BookingLedgerIndexRepository>.Instance);
        _posting = new FinancialPostingService(ledger, index);
        _billing = new BillingService(_store, config, ledger, index, _posting, new AccountChartService(config), new BillingSequenceStore(_store, config), new FixedBillingClock(_now));
        await config.SaveAsync(new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            Settings = new Dictionary<string, string> { ["HotelName"] = "Hotel Test", ["TaxRateStay"] = "10", ["Currency"] = "EUR" }
        });
    }

    public Task DisposeAsync()
    {
        _store.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_booking_without_a_party_map_gives_every_role_to_the_main_guest()
    {
        var stay = await SeedAsync("default");
        var parties = await _billing.GetBookingPartiesAsync(stay.BookingId, 2026);
        Assert.True(parties.Derived);
        Assert.Equal(BookingPartyRole.Known.Count, parties.Parties!.Count);
        Assert.All(parties.Parties, party => Assert.Equal(stay.GuestId, party.ClientId));
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", stay.BookingId);
        Assert.Null(booking!.BillingParties);
    }

    [Fact]
    public async Task A_separate_booker_and_company_payer_drive_the_draft()
    {
        var stay = await SeedAsync("split");
        var bookerId = await _store.CreateAsync("clients", "booker", new ClientStorageModel { LastName = "Booker", FirstName = "Bea", Nation = "IT" });
        var company = await _billing.CreatePayerAsync(new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Acme GmbH", Country: "DE", VatNumber: "DE123"));
        await _billing.SaveBookingPartiesAsync(stay.BookingId, 2026, new BookingPartiesDto(
        [
            new(BookingPartyRole.Guest, stay.GuestId),
            new(BookingPartyRole.Booker, bookerId),
            new(BookingPartyRole.Payer, null, company.Id),
            new(BookingPartyRole.InvoiceRecipient, null, company.Id)
        ]));

        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(stay.BookingId, 2026));
        Assert.Equal(company.Id, draft.PayerId);
        Assert.Equal("Acme GmbH", draft.Payer?.Name);
        Assert.Equal("DE123", draft.Payer?.VatNumber);
    }

    [Fact]
    public async Task An_issued_snapshot_keeps_the_payer_after_the_party_map_changes()
    {
        var stay = await SeedAsync("frozen");
        var company = await _billing.CreatePayerAsync(new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Acme GmbH", Country: "DE"));
        await _billing.SaveBookingPartiesAsync(stay.BookingId, 2026, new BookingPartiesDto(
        [
            new(BookingPartyRole.Guest, stay.GuestId),
            new(BookingPartyRole.Payer, null, company.Id)
        ]));
        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(stay.BookingId, 2026));
        var issued = await _billing.IssueAsync(draft.Id!, new BillingIssueRequest(draft.Id, "Clerk"));
        Assert.Equal("Acme GmbH", issued.Payer?.Name);

        await _billing.SaveBookingPartiesAsync(stay.BookingId, 2026, new BookingPartiesDto(
        [
            new(BookingPartyRole.Guest, stay.GuestId),
            new(BookingPartyRole.Payer, stay.GuestId)
        ]));

        var again = await _billing.GetDocumentAsync(issued.Id!);
        var snapshot = await _billing.GetIssuedSnapshotAsync(issued.Id!);
        Assert.Equal("Acme GmbH", again!.Payer?.Name);
        Assert.Equal("Acme GmbH", snapshot!.Payer?.Name);
        Assert.Equal(company.Id, again.PayerId);
    }

    private async Task<(string BookingId, string GuestId)> SeedAsync(string suffix)
    {
        var roomId = await _store.CreateAsync("rooms", "room-" + suffix, new RoomStorageModel { Name = "R" + suffix, Capacity = 2 });
        var guestId = await _store.CreateAsync("clients", "guest-" + suffix, new ClientStorageModel { LastName = "Guest" + suffix, FirstName = "Pat", Nation = "IT" });
        var bookingId = await _store.CreateAsync("bookings", "2026_" + suffix, new BookingStorageModel
        {
            Year = 2026,
            ClientId = guestId,
            RoomId = roomId,
            ArrivalDate = new DateOnly(2026, 6, 1),
            DepartureDate = new DateOnly(2026, 6, 3),
            Status = "Confirmed"
        });
        var chart = AccountChart.Usali;
        await _posting.PostGuestChargeAsync(_now, "booking_stay_charge", "Stay", 100m, 10m, true, chart.GuestLedger, "asset", chart.RoomRevenue, "revenue", chart.OutputTax, bookingId, sourceType: "booking", sourceId: bookingId);
        return (bookingId, guestId);
    }
}
