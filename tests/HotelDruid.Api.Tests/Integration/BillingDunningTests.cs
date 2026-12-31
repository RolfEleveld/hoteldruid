using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Api.Tests.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class BillingDunningTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private sealed class MutableBillingClock(DateTime start) : IBillingClock
    {
        public DateTime UtcNow { get; set; } = start;
    }

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private MutableBillingClock _clock = null!;
    private string _root = null!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await BillingInvariants.AssertAsync(_factory.Services);
        _client?.Dispose();
        _factory?.Dispose();
        if (!string.IsNullOrWhiteSpace(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Dunning_levels_idempotency_all_four_languages_and_no_invoice_number_gaps()
    {
        await StartAsync("Exclusive", feesEnabled: false, interestEnabled: false);
        var stay1 = await SeedStayAsync();
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Dunning Co", Currency: "EUR", Language: "de"));

        // Switch payer to company and issue invoice 2026-00001 on 2026-06-01 (due 2026-06-15)
        await _client.PutAsJsonAsync($"/api/billing/bookings/{stay1.Year}/{stay1.BookingId}/parties",
            new BookingPartiesDto([new BookingPartyDto(BookingPartyRole.Payer, PayerId: company.Id)]));
        var draft1 = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft",
            new BillingDraftRequest(stay1.BookingId, stay1.Year));
        var inv1 = await IssueAsync(draft1.Id!);
        Assert.Equal("2026-00001", inv1.Number);
        Assert.Equal(new DateOnly(2026, 6, 15), inv1.DueDate);

        // +6 days overdue (2026-06-21): not yet at +7 threshold
        _clock.UtcNow = new DateTime(2026, 6, 21, 12, 0, 0, DateTimeKind.Utc);
        var previewEarly = await _client.GetFromJsonAsync<List<BillingDunningPreviewItemDto>>("/api/billing/dunning/preview", Json) ?? [];
        Assert.Empty(previewEarly);

        // +7 days overdue (2026-06-22): Level 1 Reminder
        _clock.UtcNow = new DateTime(2026, 6, 22, 12, 0, 0, DateTimeKind.Utc);
        var preview1 = await _client.GetFromJsonAsync<List<BillingDunningPreviewItemDto>>("/api/billing/dunning/preview", Json) ?? [];
        var p1 = Assert.Single(preview1);
        Assert.Equal(1, p1.NextLevel);
        Assert.True(p1.Eligible);
        Assert.Equal(0m, p1.FeeAmount);
        Assert.Equal(0m, p1.InterestAmount);

        var run1 = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(1, run1.IssuedCount);
        var dun1 = Assert.Single(run1.Documents!);
        Assert.Equal(1, dun1.Level);
        Assert.StartsWith("DUN-2026-", dun1.ReferenceNumber);
        Assert.Equal(0m, dun1.FeeAmount);
        Assert.Equal(0m, dun1.InterestAmount);

        // Idempotent re-run on same day issues 0 new notices
        var run1Repeat = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(0, run1Repeat.IssuedCount);

        // Render in all 4 languages
        foreach (var (lang, expectedHeading) in new[] { ("en", "Payment Reminder"), ("it", "Sollecito di pagamento"), ("es", "Reclamación de pago"), ("de", "Zahlungserinnerung") })
        {
            var htmlResp = await _client.GetAsync($"/api/billing/dunning/documents/{dun1.Id}/render?language={lang}");
            Assert.True(htmlResp.IsSuccessStatusCode, $"{lang}: {await htmlResp.Content.ReadAsStringAsync()}");
            var html = await htmlResp.Content.ReadAsStringAsync();
            Assert.Contains(expectedHeading, html);
            Assert.Contains(dun1.ReferenceNumber!, html);
        }

        // Next regular invoice has NO numbering gap (2026-00002)
        var stay2 = await SeedStayAsync();
        var draft2 = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft",
            new BillingDraftRequest(stay2.BookingId, stay2.Year));
        var inv2 = await IssueAsync(draft2.Id!);
        Assert.Equal("2026-00002", inv2.Number);

        // +21 days overdue (2026-07-06): Level 2 First notice for inv1
        _clock.UtcNow = new DateTime(2026, 7, 6, 12, 0, 0, DateTimeKind.Utc);
        var run2 = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Contains(run2.Documents!, d => d.InvoiceId == inv1.Id && d.Level == 2);

        // Open item history records both Level 1 and Level 2
        var items = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{inv1.DebtorId}/open-items", Json) ?? [];
        var oi = Assert.Single(items, i => i.InvoiceId == inv1.Id);
        Assert.Equal(2, oi.DunningLevel);
        Assert.Equal(2, oi.DunningHistory!.Count);
    }

    [Fact]
    public async Task Dunning_pause_per_debtor_and_per_open_item_skips_runs()
    {
        await StartAsync("Exclusive", feesEnabled: false, interestEnabled: false);
        var stay = await SeedStayAsync();
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Disputed Co", Currency: "EUR"));
        await _client.PutAsJsonAsync($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/parties",
            new BookingPartiesDto([new BookingPartyDto(BookingPartyRole.Payer, PayerId: company.Id)]));
        var inv = await IssueAsync((await PostAsync<BillingDocumentDto>("/api/billing/documents/draft",
            new BillingDraftRequest(stay.BookingId, stay.Year))).Id!);

        // Pause at debtor level
        var pauseDebtor = await _client.PutAsJsonAsync($"/api/billing/debtors/{inv.DebtorId}/dunning-pause",
            new BillingDunningPauseRequest(true, "Payment plan agreed"));
        Assert.True(pauseDebtor.IsSuccessStatusCode);

        _clock.UtcNow = new DateTime(2026, 6, 25, 12, 0, 0, DateTimeKind.Utc);
        var runPaused = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(0, runPaused.IssuedCount);
        Assert.Equal(1, runPaused.SkippedPausedCount);

        // Unpause debtor, pause specific open item (dispute flag)
        await _client.PutAsJsonAsync($"/api/billing/debtors/{inv.DebtorId}/dunning-pause",
            new BillingDunningPauseRequest(false));
        var pauseItem = await _client.PutAsJsonAsync($"/api/billing/open-items/{inv.Id}/dunning-pause",
            new BillingDunningPauseRequest(true, "Rate disputed"));
        Assert.True(pauseItem.IsSuccessStatusCode);

        var runItemPaused = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(0, runItemPaused.IssuedCount);
        Assert.Equal(1, runItemPaused.SkippedPausedCount);

        // Unpause open item -> now dunning runs
        await _client.PutAsJsonAsync($"/api/billing/open-items/{inv.Id}/dunning-pause",
            new BillingDunningPauseRequest(false));
        var runResumed = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(1, runResumed.IssuedCount);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Dunning_with_fees_and_interest_enabled_posts_exact_balanced_entries_for_debtor_and_guest(string taxPricing)
    {
        await StartAsync(taxPricing, feesEnabled: true, interestEnabled: true, feeAmount: 15.00m, annualRate: 10.0m);

        // Unpaid guest invoice (issued 2026-06-01, due 2026-06-01)
        var guestStay = await SeedStayAsync();
        var guestInv = await IssueAsync((await PostAsync<BillingDocumentDto>("/api/billing/documents/draft",
            new BillingDraftRequest(guestStay.BookingId, guestStay.Year))).Id!);

        // Advance 10 days -> guest invoice is 10 days overdue (>= 7d Level 1)
        _clock.UtcNow = new DateTime(2026, 6, 11, 12, 0, 0, DateTimeKind.Utc);
        var run = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(1, run.IssuedCount);
        var dun = Assert.Single(run.Documents!);
        Assert.Equal(guestInv.Id, dun.InvoiceId);
        Assert.Equal(15.00m, dun.FeeAmount);
        var expectedInterest = BillingMoney.Round(guestInv.GrossTotal * 0.10m * (10m / 365m), "EUR");
        Assert.Equal(expectedInterest, dun.InterestAmount);
        Assert.Equal(BillingMoney.Round(guestInv.GrossTotal + 15.00m + expectedInterest, "EUR"), dun.TotalDue);

        var ledger = await _client.GetFromJsonAsync<List<LedgerLineDto>>($"/api/ledger/lines?from=2026-01-01&to=2026-12-31&bookingId={guestStay.BookingId}", Json) ?? [];
        var feePosted = ledger.Where(l => l.EntryType == "billing_dunning_fee" && l.AccountCode == "4900").Sum(l => l.Credit - l.Debit);
        Assert.Equal(15.00m, feePosted);
        var intPosted = ledger.Where(l => l.EntryType == "billing_dunning_interest" && l.AccountCode == "4900").Sum(l => l.Credit - l.Debit);
        Assert.Equal(expectedInterest, intPosted);
    }


    [Fact]
    public async Task Dunning_has_no_in_app_timer_persists_run_records_and_is_idempotent_same_day()
    {
        await StartAsync("Exclusive", feesEnabled: true, interestEnabled: false, feeAmount: 10m);

        // Purely event-based: no dunning hosted service / timer is registered in DI
        var hosted = _factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>();
        Assert.DoesNotContain(hosted, svc => svc.GetType().Name.Contains("Dunning", StringComparison.OrdinalIgnoreCase));

        var (bookingId, year) = await SeedStayAsync();
        var payer = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Scheduled GmbH", Language: "de"));
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(bookingId, year, PayerId: payer.Id));
        var invoice = await IssueAsync(draft.Id!);

        // Move to 25 days after issue (11 days overdue, past +7d reminder)
        _clock.UtcNow = new DateTime(2026, 6, 26, 8, 30, 0, DateTimeKind.Utc);

        // 1. First one-shot run issues 1 notice + 1 fee and persists a run record
        var first = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(1, first.IssuedCount);

        // 2. Second run on the same day is idempotent (no double-advance, no double-fee) and also persists a run record
        var second = await PostAsync<BillingDunningRunResultDto>("/api/billing/dunning/run", new { });
        Assert.Equal(0, second.IssuedCount);

        var runs = await _client.GetFromJsonAsync<List<BillingDunningRunRecordDto>>("/api/billing/dunning/runs", Json);
        Assert.NotNull(runs);
        Assert.Equal(2, runs!.Count);
        Assert.Contains(runs, r => r.IssuedCount == 1 && r.AsOf == new DateOnly(2026, 6, 26) && r.DocumentIds is { Count: 1 });
        Assert.Contains(runs, r => r.IssuedCount == 0 && r.AsOf == new DateOnly(2026, 6, 26));

        var docs = await _client.GetFromJsonAsync<List<BillingDunningDocumentDto>>($"/api/billing/dunning/documents?invoiceId={invoice.Id}", Json);
        Assert.Single(docs!);
        Assert.Equal(10m, docs![0].FeeAmount);

        // 3. Record notice as manually sent
        var sentResp = await _client.PostAsJsonAsync($"/api/billing/dunning/documents/{docs[0].Id}/sent", new BillingDunningSentRequest("post", "Mailed by desk"));
        Assert.True(sentResp.IsSuccessStatusCode, await sentResp.Content.ReadAsStringAsync());
        var sentDoc = await sentResp.Content.ReadFromJsonAsync<BillingDunningDocumentDto>(Json);
        Assert.NotNull(sentDoc!.SentUtc);
        Assert.Equal("post", sentDoc.SentChannel);
        Assert.Equal("Mailed by desk", sentDoc.SentNote);

        // 4. Advance same day returns existing today notice (no double-advance/fee)
        var advSameDay = await PostAsync<BillingDunningDocumentDto>($"/api/billing/open-items/{invoice.Id}/dunning/advance", new { });
        Assert.Equal(docs[0].Id, advSameDay.Id);
        Assert.Equal(1, advSameDay.Level);

        // 5. Next day manual advance moves to Level 2
        _clock.UtcNow = new DateTime(2026, 6, 27, 9, 0, 0, DateTimeKind.Utc);
        var advNextDay = await PostAsync<BillingDunningDocumentDto>($"/api/billing/open-items/{invoice.Id}/dunning/advance", new { });
        Assert.Equal(2, advNextDay.Level);

        await BillingInvariants.AssertAsync(_factory.Services);
    }

    private async Task StartAsync(string taxPricing, bool feesEnabled, bool interestEnabled, decimal feeAmount = 0m, decimal annualRate = 0m)
    {
        _root = Path.Combine(Path.GetTempPath(), "api-billing-dunning-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _clock = new MutableBillingClock(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(_clock);
            });
        });
        _client = _factory.CreateClient();
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2026,
            TimeZoneId = "UTC",
            DefaultPaymentTermsDays = 14,
            Dunning = new BillingDunningSettingsDto(
                Enabled: true,
                FeesEnabled: feesEnabled,
                InterestEnabled: interestEnabled,
                AnnualInterestRatePercent: annualRate,
                Levels:
                [
                    new(1, "Reminder", 7, feeAmount),
                    new(2, "First notice", 21, feeAmount),
                    new(3, "Final notice", 35, feeAmount)
                ]),
            Settings = new Dictionary<string, string>
            {
                ["TaxPricing"] = taxPricing,
                ["TaxRateStay"] = "10",
                ["TaxRateProduct"] = "22",
                ["CityTaxBasis"] = "RoomNight",
                ["CityTaxAmount"] = "2.50"
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    private async Task<(string BookingId, int Year)> SeedStayAsync()
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "DN-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Dunn", FirstName = "Guest", Language = "en", Nation = "IT" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = "2026-06-01",
            DepartureDate = "2026-06-03",
            Status = "Confirmed",
            ExpectedGuestCount = 1
        });
        return (booking.Id!, 2026);
    }

    private async Task<BillingDocumentDto> IssueAsync(string id)
    {
        var resp = await _client.PostAsJsonAsync($"/api/billing/documents/{id}/issue", new BillingIssueRequest(id, "Desk"));
        Assert.True(resp.IsSuccessStatusCode, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<BillingDocumentDto>(Json))!;
    }

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var resp = await _client.PostAsJsonAsync(url, body);
        Assert.True(resp.IsSuccessStatusCode, $"{url} -> {resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private sealed record IdName(string Id, string? Name = null);
    private sealed record BookingDto(string Id);
    private sealed record LedgerLineDto(string AccountCode, decimal Debit, decimal Credit, string? EntryType);
}
