using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

public class BookingOpenDueTests : IAsyncLifetime
{
    private string _root = null!;
    private LedgerRepository _ledger = null!;
    private BookingLedgerIndexRepository _index = null!;
    private FinancialPostingService _posting = null!;
    private static readonly DateTime Day = new(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"HotelDruid-open-due-{Guid.NewGuid()}");
        Directory.CreateDirectory(_root);
        _ledger = new LedgerRepository(_root, NullLogger<LedgerRepository>.Instance);
        _index = new BookingLedgerIndexRepository(_root, NullLogger<BookingLedgerIndexRepository>.Instance);
        _posting = new FinancialPostingService(_ledger, _index);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _ledger.Dispose();
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); }
            catch { /* the next test uses its own folder */ }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Amount_IsRememberedAfterTheLedgerIsGone_AndRecountsWhenMoneyIsPosted()
    {
        await PostAsync("stay-1", "booking_stay_charge", 100m, HotelAccounts.GuestLedger, "asset", HotelAccounts.RoomRevenue, "revenue");
        var first = OpenDue();
        Assert.Equal(100m, await first.AmountAsync("stay-1", AccountChart.Usali));
        Assert.True(File.Exists(Path.Combine(_root, "bookings", "stay-1", "_open_due.json")));

        await PostAsync("stay-1", "booking_payment", 40m, HotelAccounts.Cash, "asset", HotelAccounts.GuestLedger, "asset");
        Assert.Equal(60m, await first.AmountAsync("stay-1", AccountChart.Usali));

        var ledgerDir = Path.Combine(_root, "ledger");
        if (Directory.Exists(ledgerDir))
            Directory.Delete(ledgerDir, recursive: true);

        var restarted = OpenDue();
        Assert.Equal(60m, await restarted.AmountAsync("stay-1", AccountChart.Usali));
    }

    [Fact]
    public async Task Amount_ForAnotherChart_IsCountedApartFromTheStoredFigure()
    {
        await PostAsync("stay-2", "booking_stay_charge", 100m, HotelAccounts.GuestLedger, "asset", HotelAccounts.RoomRevenue, "revenue");
        var due = OpenDue();
        Assert.Equal(100m, await due.AmountAsync("stay-2", AccountChart.Usali));

        Assert.Equal(0m, await due.AmountAsync("stay-2", AccountChart.SwissKmu));
        Assert.Equal(100m, await OpenDue().AmountAsync("stay-2", AccountChart.Usali));
    }

    private BookingOpenDue OpenDue()
        => new(_ledger, _index, new FixedChart(), _root, NullLogger<BookingOpenDue>.Instance);

    private Task PostAsync(string bookingId, string entryType, decimal amount, string debit, string debitGroup, string credit, string creditGroup)
        => _posting.PostBalancedAsync(Day, entryType, entryType, amount, debit, debitGroup, credit, creditGroup, bookingId: bookingId, sourceType: "booking", sourceId: Guid.NewGuid().ToString("N"));

    private sealed class FixedChart : IAccountChart
    {
        public Task<AccountChart> CurrentAsync() => Task.FromResult(AccountChart.Usali);
    }
}
