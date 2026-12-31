using System.Net;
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
public sealed class BillingPrepaymentTests : IAsyncLifetime
{
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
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

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Guest_prepayment_percent_payment_and_final_settlement_exact_amounts(string taxPricing)
    {
        await StartAsync(taxPricing, vatOnPrepayments: true);
        var stay = await SeedStayAsync(arrival: new DateTime(2026, 7, 10), departure: new DateTime(2026, 7, 12));

        // 2 nights @ 100 = 200 net + 20 VAT = 220 gross (Exclusive), or 200 gross = 181.82 net + 18.18 VAT (Inclusive)
        // Plus city tax 2 nights * 2.50 = 5.00
        var prepayDraft = await PostAsync<BillingDocumentDto>("/api/billing/prepayments", new BillingPrepaymentRequest(
            BookingId: stay.BookingId, Year: stay.Year, Percent: 50m, Description: "50% deposit"));
        Assert.Equal(BillingDocumentType.PrepaymentInvoice, prepayDraft.Type);

        var prepayIssued = await IssueAsync(prepayDraft.Id!);
        Assert.Equal(BillingDocumentState.Issued, prepayIssued.State);
        Assert.False(string.IsNullOrWhiteSpace(prepayIssued.Number));

        if (taxPricing == "Exclusive")
        {
            Assert.Equal(100.00m, prepayIssued.NetTotal);
            Assert.Equal(10.00m, prepayIssued.TaxTotal);
            Assert.Equal(110.00m, prepayIssued.GrossTotal);
        }
        else
        {
            Assert.Equal(90.91m, prepayIssued.NetTotal);
            Assert.Equal(9.09m, prepayIssued.TaxTotal);
            Assert.Equal(100.00m, prepayIssued.GrossTotal);
        }

        // Record prepayment payment -> posts to GuestDeposits (2400)
        var payResp = await _client.PostAsJsonAsync($"/api/billing/documents/{prepayIssued.Id}/payments",
            new BillingPrepaymentPaymentRequest(prepayIssued.GrossTotal, "transfer", "DEP-1", "dep-key-1"));
        Assert.True(payResp.IsSuccessStatusCode, await payResp.Content.ReadAsStringAsync());

        // Idempotent retry does not double-post
        var payRetry = await _client.PostAsJsonAsync($"/api/billing/documents/{prepayIssued.Id}/payments",
            new BillingPrepaymentPaymentRequest(prepayIssued.GrossTotal, "transfer", "DEP-1", "dep-key-1"));
        Assert.True(payRetry.IsSuccessStatusCode, await payRetry.Content.ReadAsStringAsync());

        var ledgerBeforeFinal = await LedgerAsync(stay);
        var depositsHeld = ledgerBeforeFinal.Where(l => l.AccountCode == "2400").Sum(l => l.Credit - l.Debit);
        Assert.Equal(prepayIssued.GrossTotal, depositsHeld);

        // Final invoice deducts prepayment line-wise (net & VAT per rate) and never double-deducts via PrepaidAmount
        var finalDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/final",
            new BillingDraftRequest(stay.BookingId, stay.Year));
        Assert.Equal(BillingDocumentType.FinalInvoice, finalDraft.Type);
        var finalIssued = await IssueAsync(finalDraft.Id!);

        Assert.Equal(0m, finalIssued.PrepaidAmount);
        Assert.NotNull(finalIssued.PrepaymentDeductions);
        var deduction = Assert.Single(finalIssued.PrepaymentDeductions!);
        Assert.Equal(prepayIssued.Id, deduction.PrepaymentDocumentId);
        Assert.Equal(prepayIssued.GrossTotal, deduction.Gross);

        if (taxPricing == "Exclusive")
        {
            // Stay 220 (200+20) + City tax 5 - Prepayment 110 (100+10) = 115 gross (105 net incl city tax, 10 VAT)
            Assert.Equal(115.00m, finalIssued.GrossTotal);
            Assert.Equal(10.00m, finalIssued.TaxTotal);
            Assert.Equal(225.00m, finalIssued.GrossTotal + prepayIssued.GrossTotal);
            Assert.Equal(20.00m, finalIssued.TaxTotal + prepayIssued.TaxTotal);
        }
        else
        {
            // Stay 200 (181.82+18.18) + City tax 5 - Prepayment 100 (90.91+9.09) = 105 gross
            Assert.Equal(105.00m, finalIssued.GrossTotal);
            Assert.Equal(9.09m, finalIssued.TaxTotal);
            Assert.Equal(205.00m, finalIssued.GrossTotal + prepayIssued.GrossTotal);
            Assert.Equal(18.18m, finalIssued.TaxTotal + prepayIssued.TaxTotal);
        }

        // GuestDeposits (2400) is cleared to 0 after settlement
        var ledgerAfterFinal = await LedgerAsync(stay);
        var depositsAfter = ledgerAfterFinal.Where(l => l.AccountCode == "2400").Sum(l => l.Credit - l.Debit);
        Assert.Equal(0m, depositsAfter);

        // Prepayment cannot be deducted a second time
        var updatedPrepay = await _client.GetFromJsonAsync<BillingDocumentDto>($"/api/billing/documents/{prepayIssued.Id}", Json);
        Assert.Equal(prepayIssued.GrossTotal, updatedPrepay!.DeductedAmount);
    }

    [Fact]
    public async Task Prepayment_without_vat_when_configured_off_keeps_full_vat_on_final()
    {
        await StartAsync("Exclusive", vatOnPrepayments: false);
        var stay = await SeedStayAsync(arrival: new DateTime(2026, 7, 10), departure: new DateTime(2026, 7, 12));

        var prepayDraft = await PostAsync<BillingDocumentDto>("/api/billing/prepayments", new BillingPrepaymentRequest(
            BookingId: stay.BookingId, Year: stay.Year, Amount: 100.00m));
        var prepayIssued = await IssueAsync(prepayDraft.Id!);

        Assert.Equal(100.00m, prepayIssued.NetTotal);
        Assert.Equal(0.00m, prepayIssued.TaxTotal);
        Assert.Equal(100.00m, prepayIssued.GrossTotal);
        Assert.Equal(BillingTaxCategory.OutsideScope, prepayIssued.Lines![0].TaxCategory);

        await _client.PostAsJsonAsync($"/api/billing/documents/{prepayIssued.Id}/payments",
            new BillingPrepaymentPaymentRequest(100.00m, "transfer", "DEP-NOVAT", "dep-novat-1"));

        var finalDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/final",
            new BillingDraftRequest(stay.BookingId, stay.Year));
        var finalIssued = await IssueAsync(finalDraft.Id!);

        // Stay 220 (200+20 VAT) + City tax 5 - Prepayment 100 (0 VAT) = 125 gross, full 20 VAT on final
        Assert.Equal(20.00m, finalIssued.TaxTotal);
        Assert.Equal(125.00m, finalIssued.GrossTotal);
        Assert.Equal(225.00m, finalIssued.GrossTotal + prepayIssued.GrossTotal);
    }

    [Fact]
    public async Task Debtor_prepayment_posts_ar_and_open_item_then_settles_on_final()
    {
        await StartAsync("Exclusive", vatOnPrepayments: true);
        var stay = await SeedStayAsync(arrival: new DateTime(2026, 7, 10), departure: new DateTime(2026, 7, 12));

        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Alpine Tours AG", Currency: "EUR", Country: "CH"));
        var folios = await FoliosAsync(stay);
        var guestFolio = Assert.Single(folios);

        // Switch booking payer to company
        var saveParties = await _client.PutAsJsonAsync($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/parties",
            new BookingPartiesDto([new BookingPartyDto(BookingPartyRole.Payer, PayerId: company.Id)]));
        Assert.True(saveParties.IsSuccessStatusCode, await saveParties.Content.ReadAsStringAsync());

        // Issue prepayment to company debtor
        var prepayDraft = await PostAsync<BillingDocumentDto>("/api/billing/prepayments", new BillingPrepaymentRequest(
            BookingId: stay.BookingId, Year: stay.Year, FolioId: guestFolio.Id, PayerId: company.Id, Amount: 100.00m));
        var prepayIssued = await IssueAsync(prepayDraft.Id!);

        Assert.NotNull(prepayIssued.DebtorId);
        Assert.Equal(DateOnly.FromDateTime(FixedNow).AddDays(14), prepayIssued.DueDate);
        Assert.Equal(110.00m, prepayIssued.GrossTotal);

        // Check AR open item created for prepayment
        var items = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{prepayIssued.DebtorId}/open-items", Json) ?? [];
        var prepayItem = Assert.Single(items, i => i.InvoiceId == prepayIssued.Id);
        Assert.Equal(110.00m, prepayItem.OpenAmount);

        // Pay the prepayment invoice
        var payResp = await _client.PostAsJsonAsync($"/api/billing/documents/{prepayIssued.Id}/payments",
            new BillingPrepaymentPaymentRequest(110.00m, "transfer", "CO-DEP", "co-dep-1"));
        Assert.True(payResp.IsSuccessStatusCode, await payResp.Content.ReadAsStringAsync());

        var itemsAfterPay = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{prepayIssued.DebtorId}/open-items", Json) ?? [];
        Assert.Equal(0m, itemsAfterPay.Single(i => i.InvoiceId == prepayIssued.Id).OpenAmount);

        // Issue final invoice to company
        var finalDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/final",
            new BillingDraftRequest(stay.BookingId, stay.Year, FolioId: guestFolio.Id, PayerId: company.Id));
        var finalIssued = await IssueAsync(finalDraft.Id!);

        Assert.Equal(115.00m, finalIssued.GrossTotal);
        var itemsAfterFinal = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{prepayIssued.DebtorId}/open-items", Json) ?? [];
        var finalItem = Assert.Single(itemsAfterFinal, i => i.InvoiceId == finalIssued.Id);
        Assert.Equal(115.00m, finalItem.OpenAmount);
    }

    [Fact]
    public async Task Cancellation_refunds_prepayment_minus_non_refundable_penalty()
    {
        await StartAsync("Exclusive", vatOnPrepayments: true);
        // Arrival in 5 days -> inside 7d..2d window => 50% cancellation penalty on 220 stay = 110 penalty
        var stay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(5), departure: FixedNow.Date.AddDays(7));

        // Take 75% prepayment = 165 gross (150 net + 15 VAT)
        var prepayDraft = await PostAsync<BillingDocumentDto>("/api/billing/prepayments", new BillingPrepaymentRequest(
            BookingId: stay.BookingId, Year: stay.Year, Percent: 75m));
        var prepayIssued = await IssueAsync(prepayDraft.Id!);
        Assert.Equal(165.00m, prepayIssued.GrossTotal);

        await _client.PostAsJsonAsync($"/api/billing/documents/{prepayIssued.Id}/payments",
            new BillingPrepaymentPaymentRequest(165.00m, "transfer", "DEP-CAN", "dep-can-1"));

        // Cancel booking -> 50% penalty = 110 retained, 55 refunded via credit note against prepayment!
        var cancelResp = await _client.PostAsync($"/api/bookings/{stay.Year}/{stay.BookingId}/cancel", null);
        Assert.True(cancelResp.IsSuccessStatusCode, await cancelResp.Content.ReadAsStringAsync());

        var docs = await DocumentsAsync(stay);
        var credit = Assert.Single(docs, d => d.Type == BillingDocumentType.CreditNote && BillingDocumentState.IsIssuedFamily(d.State));
        Assert.Equal(prepayIssued.Id, credit.RelatedDocumentId);
        Assert.Equal(55.00m, credit.GrossTotal);
        Assert.Equal(50.00m, credit.NetTotal);
        Assert.Equal(5.00m, credit.TaxTotal);

        // Remaining prepayment (110) covers the 110 penalty -> final invoice is 0.00!
        var finalDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/final",
            new BillingDraftRequest(stay.BookingId, stay.Year));
        var finalIssued = await IssueAsync(finalDraft.Id!);
        Assert.Equal(0.00m, finalIssued.GrossTotal);
    }

    [Fact]
    public async Task Crash_injection_during_prepayment_issue_and_payment_recovers_cleanly()
    {
        await StartAsync("Exclusive", vatOnPrepayments: true);
        var stay = await SeedStayAsync(arrival: new DateTime(2026, 7, 10), departure: new DateTime(2026, 7, 12));

        var prepayDraft = await PostAsync<BillingDocumentDto>("/api/billing/prepayments", new BillingPrepaymentRequest(
            BookingId: stay.BookingId, Year: stay.Year, Percent: 50m));

        // Crash during prepayment issue
        await ArmAndRestartAsync(() => _client.PostAsJsonAsync($"/api/billing/documents/{prepayDraft.Id}/issue",
            new BillingIssueRequest(prepayDraft.Id, "Desk")));

        var docs = await DocumentsAsync(stay);
        var issued = docs.FirstOrDefault(d => d.Id == prepayDraft.Id && d.State == BillingDocumentState.Issued)
            ?? await IssueAsync(prepayDraft.Id!);

        // Crash during prepayment payment
        await ArmAndRestartAsync(() => _client.PostAsJsonAsync($"/api/billing/documents/{issued.Id}/payments",
            new BillingPrepaymentPaymentRequest(issued.GrossTotal, "transfer", "CRASH-PP", "crash-pp-1")));

        // Retry idempotently after restart
        var retryPay = await _client.PostAsJsonAsync($"/api/billing/documents/{issued.Id}/payments",
            new BillingPrepaymentPaymentRequest(issued.GrossTotal, "transfer", "CRASH-PP", "crash-pp-1"));
        Assert.True(retryPay.IsSuccessStatusCode, await retryPay.Content.ReadAsStringAsync());

        var after = await _client.GetFromJsonAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}", Json);
        Assert.Equal(issued.GrossTotal, after!.PaidAmount);
    }

    private async Task ArmAndRestartAsync(Func<Task<HttpResponseMessage>> operation)
    {
        var fault = _factory.Services.GetRequiredService<BillingFault>();
        fault.FailAfterWrites = fault.Writes + 1;
        try { await operation(); } catch { }
        fault.FailAfterWrites = null;

        _client.Dispose();
        _factory.Dispose();
        await StartAsync("Exclusive", vatOnPrepayments: true, root: _root);
        await _factory.Services.GetRequiredService<BillingService>().RecoverWriteAheadAsync();
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    private async Task StartAsync(string taxPricing, bool vatOnPrepayments, string? root = null)
    {
        _root = root ?? Path.Combine(Path.GetTempPath(), "api-billing-prepay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(new FixedBillingClock(FixedNow));
            });
        });
        _client = _factory.CreateClient();
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2026,
            TimeZoneId = "UTC",
            DefaultPaymentTermsDays = 14,
            VatOnPrepayments = vatOnPrepayments,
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

    private async Task<(string BookingId, int Year)> SeedStayAsync(DateTime arrival, DateTime departure)
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "PP-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Prepay", FirstName = "Guest", Language = "en", Nation = "IT" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = arrival.ToString("yyyy-MM-dd"),
            DepartureDate = departure.ToString("yyyy-MM-dd"),
            Status = "Confirmed",
            ExpectedGuestCount = 1
        });
        return (booking.Id!, 2026);
    }

    private async Task<List<BillingFolioDto>> FoliosAsync((string BookingId, int Year) stay)
        => await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/folios", Json) ?? [];

    private async Task<List<BillingDocumentDto>> DocumentsAsync((string BookingId, int Year) stay)
        => await _client.GetFromJsonAsync<List<BillingDocumentDto>>($"/api/billing/documents?bookingId={stay.BookingId}&year={stay.Year}", Json) ?? [];

    private async Task<List<LedgerLineDto>> LedgerAsync((string BookingId, int Year) stay)
        => await _client.GetFromJsonAsync<List<LedgerLineDto>>($"/api/ledger/lines?from=2026-01-01&to=2026-12-31&bookingId={stay.BookingId}", Json) ?? [];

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
