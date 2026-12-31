using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HotelDruid.Api.Tests.Services;

public sealed class BillingFoundationTests : IAsyncLifetime
{
    private string _root = null!;
    private FileKeyValueStore _store = null!;
    private SystemConfigurationStore _config = null!;
    private LedgerRepository _ledger = null!;
    private BookingLedgerIndexRepository _index = null!;
    private FinancialPostingService _posting = null!;
    private BillingSequenceStore _sequences = null!;
    private BillingService _billing = null!;
    private readonly DateTime _now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "billing-foundation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _store = new FileKeyValueStore(_root, NullLogger<FileKeyValueStore>.Instance);
        _config = new SystemConfigurationStore(_store);
        _ledger = new LedgerRepository(_root, NullLogger<LedgerRepository>.Instance);
        _index = new BookingLedgerIndexRepository(_root, NullLogger<BookingLedgerIndexRepository>.Instance);
        _posting = new FinancialPostingService(_ledger, _index);
        _sequences = new BillingSequenceStore(_store, _config);
        _billing = new BillingService(
            _store,
            _config,
            _ledger,
            _index,
            _posting,
            new AccountChartService(_config),
            _sequences,
            new FixedBillingClock(_now));

        await _config.SaveAsync(new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2026,
            Settings = new Dictionary<string, string>
            {
                ["HotelName"] = "Hotel Test",
                ["HotelVatNumber"] = "IT123",
                ["TaxPricing"] = "Inclusive",
                ["TaxRateStay"] = "10",
                ["Currency"] = "EUR"
            }
        });
    }

    public Task DisposeAsync()
    {
        _store.Dispose();
        _ledger.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Numbering_is_gap_free_across_two_invoices()
    {
        var first = await IssueStayAsync("gap-a", 2026);
        var second = await IssueStayAsync("gap-b", 2026);
        Assert.Equal("2026-00001", first.Number);
        Assert.Equal("2026-00002", second.Number);
        Assert.Equal(2, await _sequences.PeekLastAsync("hotel", BillingDocumentType.Invoice, 2026));
    }

    [Fact]
    public async Task Concurrent_issue_does_not_reuse_a_number()
    {
        var drafts = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var bookingId = await SeedStayAsync("conc-" + i, 2026, 100m);
            var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(bookingId, 2026));
            drafts.Add(draft.Id!);
        }

        var issued = await Task.WhenAll(drafts.Select(id => _billing.IssueAsync(id, new BillingIssueRequest(id))));
        var numbers = issued.Select(row => row.Number).OrderBy(value => value).ToList();
        Assert.Equal(8, numbers.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("2026-00001", numbers.First());
        Assert.Equal("2026-00008", numbers.Last());
    }

    [Fact]
    public async Task Year_rollover_starts_a_new_series()
    {
        var previous = await IssueStayAsync("year-2026", 2026);
        var next = await IssueStayAsync("year-2027", 2027);
        Assert.Equal("2026-00001", previous.Number);
        Assert.Equal("2027-00001", next.Number);
    }

    [Fact]
    public async Task Issued_document_rejects_an_edit_and_keeps_the_snapshot()
    {
        var issued = await IssueStayAsync("immutable", 2026);
        var snapshot = await _billing.GetIssuedSnapshotAsync(issued.Id!);
        Assert.NotNull(snapshot);
        var frozenGross = snapshot!.GrossTotal;

        var error = await Assert.ThrowsAsync<BillingException>(() => _billing.UpdateDraftAsync(issued.Id!, new BillingDocumentStorage
        {
            Lines = [new BillingLineStorage { Description = "Changed", Gross = 1, Net = 1 }]
        }));
        Assert.Equal(409, error.StatusCode);

        var again = await _billing.GetDocumentAsync(issued.Id!);
        Assert.Equal(frozenGross, again!.GrossTotal);
        Assert.Equal(BillingDocumentState.Issued, again.State);
    }

    [Fact]
    public void Tax_breakdown_keeps_city_tax_outside_vat_and_rounds_away_from_zero()
    {
        var chart = AccountChart.Usali;
        var lines = new List<LedgerEntry>
        {
            new() { JournalId = "j1", AccountCode = chart.RoomRevenue, Credit = 90.91m, Notes = "Stay" },
            new() { JournalId = "j1", AccountCode = chart.OutputTax, Credit = 9.09m },
            new() { JournalId = "j1", AccountCode = chart.GuestLedger, Debit = 100m },
            new() { JournalId = "j2", AccountCode = chart.CityTax, Credit = 2.50m, Notes = "City tax" },
            new() { JournalId = "j2", AccountCode = chart.GuestLedger, Debit = 2.50m }
        };
        var tax = new TaxPolicy(true, 10, null, null, null, "RoomNight", 2.50m);
        var built = BillingTax.FromLedger(lines, chart, tax, "EUR", "EUR", 1m);
        Assert.Contains(built.Lines, line => line.CityTax && line.Gross == 2.50m && line.Tax == 0);
        Assert.Contains(built.Breakdown, row => !row.CityTax && row.TaxRate == 10 && row.Tax == 9.09m);
        Assert.Contains(built.Breakdown, row => row.CityTax && row.Gross == 2.50m);
        Assert.Equal(1.01m, BillingMoney.Round(1.005m, "EUR"));
        Assert.Equal(0, BillingMoney.Decimals("JPY"));
        Assert.Equal(3, BillingMoney.Decimals("KWD"));
    }

    [Fact]
    public async Task Migration_skips_stays_that_have_no_printed_invoice()
    {
        var bookingId = await SeedStayAsync("plain", 2026, 40m);
        await _billing.MigrateAsync();
        Assert.Empty(await _billing.ListDocumentsAsync(bookingId, 2026));
        Assert.Null(await _store.GetAsync<BillingDocumentStorage>(BillingService.DocumentCollection, BillingService.MigratedDocumentId(bookingId)));
    }

    [Fact]
    public async Task Migration_carries_printed_numbers_and_the_yearly_series_forward()
    {
        await _config.SaveAsync(new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            InvoiceSequence = new Dictionary<string, int> { ["2026"] = 41 },
            Settings = new Dictionary<string, string> { ["TaxRateStay"] = "10", ["TaxPricing"] = "Inclusive" }
        });
        var bookingId = await SeedStayAsync("migrated", 2026, 80m);
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        booking!.IssuedInvoiceNumber = "2026-00041";
        await _store.UpdateAsync("bookings", bookingId, booking);

        await _billing.MigrateAsync();

        var documents = await _billing.ListDocumentsAsync(bookingId, 2026);
        var migrated = Assert.Single(documents);
        Assert.Equal("2026-00041", migrated.Number);
        Assert.Equal(BillingDocumentState.Issued, migrated.State);
        Assert.NotNull(await _billing.GetIssuedSnapshotAsync(migrated.Id!));

        var next = await IssueStayAsync("after-migrate", 2026);
        Assert.Equal("2026-00042", next.Number);
    }

    [Fact]
    public async Task Background_migration_and_parallel_reads_keep_one_document_and_gap_free_numbers()
    {
        await _config.SaveAsync(new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            InvoiceSequence = new Dictionary<string, int> { ["2026"] = 3 },
            Settings = new Dictionary<string, string> { ["TaxRateStay"] = "10", ["TaxPricing"] = "Inclusive" }
        });

        var migrated = new List<(string BookingId, string Number)>();
        for (var i = 1; i <= 3; i++)
        {
            var bookingId = await SeedStayAsync("race-" + i, 2026, 50m + i);
            var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
            var number = InvoiceSeries.Format(2026, i, receipt: false);
            booking!.IssuedInvoiceNumber = number;
            await _store.UpdateAsync("bookings", bookingId, booking);
            migrated.Add((bookingId, number));
        }

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = 0;
        _billing.MigrationEntered = async _ =>
        {
            if (Interlocked.Exchange(ref first, 1) == 0)
            {
                entered.TrySetResult();
                await release.Task;
            }
        };

        var background = _billing.RunBackgroundMigrationAsync();
        await entered.Task;

        var reads = migrated.Select(async row =>
        {
            await _billing.MigrateBookingAsync(row.BookingId, 2026);
            return await _billing.ListDocumentsAsync(row.BookingId, 2026);
        }).ToArray();
        var remigrate = migrated.Select(row => _billing.MigrateBookingAsync(row.BookingId, 2026)).ToArray();
        var freshId = await SeedStayAsync("race-new", 2026, 90m);
        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(freshId, 2026));
        var issue = _billing.IssueAsync(draft.Id!, new BillingIssueRequest(draft.Id, "Clerk"));

        release.TrySetResult();
        await background;
        await Task.WhenAll(reads);
        await Task.WhenAll(remigrate);
        var issued = await issue;

        foreach (var row in migrated)
        {
            var documents = await _billing.ListDocumentsAsync(row.BookingId, 2026);
            var only = Assert.Single(documents);
            Assert.Equal(row.Number, only.Number);
            Assert.Equal(BillingDocumentState.Issued, only.State);
            Assert.Equal(BillingService.MigratedDocumentId(row.BookingId), only.Id);
            Assert.NotNull(await _billing.GetIssuedSnapshotAsync(only.Id!));
        }

        Assert.Equal("2026-00004", issued.Number);
        var allNumbers = (await _billing.ListDocumentsAsync())
            .Where(document => document.State == BillingDocumentState.Issued)
            .Select(document => document.Number)
            .OrderBy(number => number)
            .ToList();
        Assert.Equal(new[] { "2026-00001", "2026-00002", "2026-00003", "2026-00004" }, allNumbers);
        Assert.Equal(4, await _sequences.PeekLastAsync("hotel", BillingDocumentType.Invoice, 2026));
    }

    [Fact]
    public async Task Retried_issue_does_not_double_post_the_ledger()
    {
        var bookingId = await SeedStayAsync("idem", 2026, 120m);
        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(bookingId, 2026));
        var first = await _billing.IssueAsync(draft.Id!, new BillingIssueRequest("same-key", "Clerk"));
        var second = await _billing.IssueAsync(draft.Id!, new BillingIssueRequest("same-key", "Clerk"));
        Assert.Equal(first.Number, second.Number);

        var lines = await _ledger.GetEntriesForBookingAsync(bookingId, DateTime.MinValue, DateTime.MaxValue);
        var stamps = lines.Where(line => string.Equals(line.SourceId, draft.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(2, stamps.Count);
        Assert.All(stamps, line => Assert.Equal("Clerk", line.CreatedBy));
        Assert.All(stamps, line => Assert.Equal(first.Number, line.PrintedInvoiceNumber));

        var chart = AccountChart.Usali;
        var totals = BookingLedgerTotals.From(lines, chart);
        Assert.Equal(120m, totals.StayTotal);
        Assert.Equal(120m, totals.TotalDue);
    }

    [Fact]
    public async Task Credit_note_issue_is_reserved_for_a_later_step()
    {
        var bookingId = await SeedStayAsync("credit", 2026, 50m);
        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(bookingId, 2026, Type: BillingDocumentType.CreditNote, RelatedDocumentId: "inv", RelationType: BillingRelationType.CreditOf));
        var invoice = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(bookingId, 2026));
        var issued = await _billing.IssueAsync(invoice.Id!, new BillingIssueRequest(invoice.Id, "Clerk"));
        var credit = await _billing.CreateCreditNoteAsync(issued.Id!, new BillingCreditRequest(Full: true));
        var credited = await _billing.IssueAsync(credit.Id!, new BillingIssueRequest(credit.Id, "Clerk"));
        Assert.Equal(BillingDocumentType.CreditNote, credited.Type);
        Assert.Equal(BillingDocumentState.Issued, credited.State);
        Assert.False(string.IsNullOrWhiteSpace(credited.Number));
        Assert.Equal(issued.Number, credited.RelatedNumber);
        var again = await _billing.IssueAsync(credit.Id!, new BillingIssueRequest(credit.Id, "Clerk"));
        Assert.Equal(credited.Number, again.Number);
    }

    [Fact]
    public async Task Guest_payer_reuses_the_client_tax_fields()
    {
        var bookingId = await SeedStayAsync("payer", 2026, 40m, taxCode: "RSSMRA80A01H501U", vat: "IT9988", nation: "IT", language: "it");
        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(bookingId, 2026));
        Assert.Equal("it", draft.Payer?.Language);
        Assert.Equal("RSSMRA80A01H501U", draft.Payer?.CodiceFiscale);
        Assert.Equal("IT9988", draft.Payer?.VatNumber);
        Assert.Equal("EUR", draft.Currency);
        Assert.Equal("EUR", draft.BaseCurrency);
        Assert.Equal(1m, draft.ExchangeRate);
    }

    private async Task<BillingDocumentDto> IssueStayAsync(string suffix, int year)
    {
        var bookingId = await SeedStayAsync(suffix, year, 100m);
        var draft = await _billing.CreateDraftFromFolioAsync(new BillingDraftRequest(bookingId, year));
        return await _billing.IssueAsync(draft.Id!, new BillingIssueRequest(draft.Id, "Clerk"));
    }

    private async Task<string> SeedStayAsync(string suffix, int year, decimal stay, string? taxCode = null, string? vat = null, string? nation = null, string? language = null)
    {
        var roomId = await _store.CreateAsync("rooms", "room-" + suffix, new RoomStorageModel { Name = "R" + suffix, Capacity = 2 });
        var clientId = await _store.CreateAsync("clients", "guest-" + suffix, new ClientStorageModel
        {
            LastName = "Guest" + suffix,
            FirstName = "Pat",
            TaxCode = taxCode,
            VatNumber = vat,
            Nation = nation,
            Language = language
        });
        var bookingId = await _store.CreateAsync("bookings", year + "_" + suffix, new BookingStorageModel
        {
            Year = year,
            ClientId = clientId,
            RoomId = roomId,
            ArrivalDate = new DateOnly(year, 6, 1),
            DepartureDate = new DateOnly(year, 6, 3),
            TariffTotalPrice = (double)stay,
            Status = "Confirmed"
        });
        var chart = AccountChart.Usali;
        await _posting.PostGuestChargeAsync(_now, "booking_stay_charge", "Stay", stay, 10m, true, chart.GuestLedger, "asset", chart.RoomRevenue, "revenue", chart.OutputTax, bookingId, sourceType: "booking", sourceId: bookingId);
        return bookingId;
    }
}
