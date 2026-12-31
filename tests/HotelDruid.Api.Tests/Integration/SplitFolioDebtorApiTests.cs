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
public sealed class SplitFolioDebtorApiTests : IAsyncLifetime
{
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-split-folio-" + Guid.NewGuid().ToString("N"));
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
            Settings = new Dictionary<string, string>
            {
                ["TaxPricing"] = "Exclusive",
                ["TaxRateStay"] = "10",
                ["TaxRateProduct"] = "22",
                ["CityTaxBasis"] = "RoomNight",
                ["CityTaxAmount"] = "2.50"
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await BillingInvariants.AssertAsync(_factory.Services);
        _client.Dispose();
        _factory.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public async Task Split_folios_invoice_independently_and_debtor_open_items_age_from_the_due_date()
    {
        var stay = await SeedStayAsync();
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Acme GmbH", Language: "de", Currency: "EUR", Country: "DE", VatNumber: "DE123"));

        var folios = await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/folios", Json);
        Assert.NotNull(folios);
        var guestFolio = Assert.Single(folios!);
        Assert.Contains(guestFolio.Charges!, charge => charge.ChargeKind == LedgerChargeKind.Stay && charge.Gross == 220.00m);
        Assert.Contains(guestFolio.Charges!, charge => charge.ChargeKind == LedgerChargeKind.Extra && charge.Gross == 61.00m);
        Assert.Contains(guestFolio.Charges!, charge => charge.ChargeKind == LedgerChargeKind.CityTax && charge.Gross == 5.00m);
        Assert.Equal(286.00m, guestFolio.ChargeTotal);

        var companyFolio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(
            stay.BookingId, stay.Year, PayerId: company.Id, Name: "Acme GmbH"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guestFolio.Id}/move", new BillingChargeMoveRequest(
            TargetFolioId: companyFolio.Id, ChargeKind: LedgerChargeKind.Stay));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        var city = await _client.PostAsJsonAsync($"/api/billing/folios/{guestFolio.Id}/move", new BillingChargeMoveRequest(
            TargetFolioId: companyFolio.Id, ChargeKind: LedgerChargeKind.CityTax));
        Assert.True(city.IsSuccessStatusCode, await city.Content.ReadAsStringAsync());

        folios = await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/folios", Json);
        companyFolio = folios!.Single(folio => folio.Id == companyFolio.Id);
        guestFolio = folios.Single(folio => folio.Id != companyFolio.Id);
        Assert.Equal(225.00m, companyFolio.ChargeTotal);
        Assert.Equal(61.00m, guestFolio.ChargeTotal);

        var companyDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(
            stay.BookingId, stay.Year, PayerId: company.Id, Type: BillingDocumentType.Invoice, FolioId: companyFolio.Id));
        Assert.Equal(225.00m, companyDraft.GrossTotal);
        Assert.Equal(20.00m, companyDraft.TaxTotal);
        Assert.Equal(5.00m, companyDraft.CityTaxTotal);
        var companyIssued = await IssueAsync(companyDraft.Id!);
        Assert.Equal(new DateOnly(2026, 6, 29), companyIssued.DueDate);
        Assert.False(string.IsNullOrWhiteSpace(companyIssued.DebtorId));

        var guestDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(
            stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice, FolioId: guestFolio.Id));
        Assert.Equal(61.00m, guestDraft.GrossTotal);
        Assert.Equal(11.00m, guestDraft.TaxTotal);
        var guestIssued = await IssueAsync(guestDraft.Id!);
        Assert.Equal(61.00m, guestIssued.GrossTotal);

        var retry = await IssueAsync(companyIssued.Id!);
        Assert.Equal(companyIssued.Number, retry.Number);

        var debtors = await _client.GetFromJsonAsync<List<BillingDebtorDto>>("/api/billing/debtors", Json);
        var debtor = Assert.Single(debtors!, row => row.PayerId == company.Id);
        Assert.Equal(225.00m, debtor.Balance);
        Assert.Equal(225.00m, debtor.Current);
        Assert.Equal(0m, debtor.Days30);

        var items = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{debtor.Id}/open-items", Json);
        var open = Assert.Single(items!);
        Assert.Equal(companyIssued.Id, open.InvoiceId);
        Assert.Equal(225.00m, open.OpenAmount);

        var paymentResponse = await _client.PostAsJsonAsync($"/api/billing/debtors/{debtor.Id}/payments", new BillingDebtorPaymentRequest(
            100.00m, "transfer", "TX-100", "pay-1",
            [new BillingAllocationDto(companyIssued.Id, Amount: 100.00m)]));
        Assert.True(paymentResponse.IsSuccessStatusCode, await paymentResponse.Content.ReadAsStringAsync());
        var payment = await paymentResponse.Content.ReadFromJsonAsync<BillingDebtorPaymentDto>(Json);
        Assert.Equal(0m, payment!.Unallocated);

        var again = await _client.PostAsJsonAsync($"/api/billing/debtors/{debtor.Id}/payments", new BillingDebtorPaymentRequest(
            100.00m, "transfer", "TX-100", "pay-1",
            [new BillingAllocationDto(companyIssued.Id, Amount: 100.00m)]));
        var replay = await again.Content.ReadFromJsonAsync<BillingDebtorPaymentDto>(Json);
        Assert.Equal(payment.Id, replay!.Id);

        items = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{debtor.Id}/open-items", Json);
        Assert.Equal(125.00m, items!.Single().OpenAmount);

        var over = await _client.PostAsJsonAsync($"/api/billing/debtors/{debtor.Id}/payments", new BillingDebtorPaymentRequest(
            200.00m, "transfer", "TX-over", "pay-over",
            [new BillingAllocationDto(companyIssued.Id, Amount: 200.00m)]));
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);

        var statement = await _client.GetAsync($"/api/billing/debtors/{debtor.Id}/statement?language=de");
        Assert.Equal(HttpStatusCode.OK, statement.StatusCode);
        var html = await statement.Content.ReadAsStringAsync();
        Assert.Contains("Kontoauszug", html);
        Assert.Contains("125.00", html);
        Assert.DoesNotContain("{{", html);

        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Moving_an_invoiced_line_credits_the_source_and_leaves_the_issued_invoice_unchanged()
    {
        var stay = await SeedStayAsync();
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Beta SA", Language: "en", Currency: "EUR"));
        var folios = await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/folios", Json);
        var guestFolio = Assert.Single(folios!);
        var extra = guestFolio.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Extra);

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(
            stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice, FolioId: guestFolio.Id));
        var issued = await IssueAsync(draft.Id!);
        var issuedGross = issued.GrossTotal;

        var companyFolio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(
            stay.BookingId, stay.Year, PayerId: company.Id, Name: "Beta SA"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guestFolio.Id}/move", new BillingChargeMoveRequest(
            TargetFolioId: companyFolio.Id, ChargeId: extra.Id));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        var frozen = await _client.GetFromJsonAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}", Json);
        Assert.Equal(issuedGross, frozen!.GrossTotal);
        Assert.Equal(BillingDocumentState.PartiallyCredited, frozen.State);

        var docs = await _client.GetFromJsonAsync<List<BillingDocumentDto>>($"/api/billing/documents?bookingId={stay.BookingId}&year={stay.Year}", Json);
        Assert.Contains(docs!, row => row.Type == BillingDocumentType.CreditNote && BillingDocumentState.IsIssuedFamily(row.State) && row.GrossTotal == 61.00m);

        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Group_default_split_keeps_room_charges_on_the_payer_and_extras_on_the_guest()
    {
        var first = await SeedStayAsync("GA", "split-party");
        await _client.PostAsJsonAsync("/api/booking-costs", new { Year = first.Year, BookingId = first.BookingId, Amount = 50.0, Description = "Minibar" });
        var folios = await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{first.Year}/{first.BookingId}/folios", Json);
        Assert.True(folios!.Count >= 2);
        var group = folios.Single(folio => folio.IsDefault);
        var guest = folios.Single(folio => !folio.IsDefault);
        Assert.Contains(group.Charges!, charge => charge.ChargeKind == LedgerChargeKind.Stay);
        Assert.DoesNotContain(group.Charges!, charge => charge.ChargeKind == LedgerChargeKind.Extra);
        Assert.Contains(guest.Charges!, charge => charge.ChargeKind == LedgerChargeKind.Extra);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    private async Task<(string BookingId, int Year)> SeedStayAsync(string suffix = "SF", string? group = null)
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = suffix + "-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Split", FirstName = "Guest", Language = "en", Nation = "IT" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = "2026-06-10",
            DepartureDate = "2026-06-12",
            Status = "Confirmed",
            ExpectedGuestCount = 1,
            GroupCode = group,
            GroupName = group
        });
        var cost = await _client.PostAsJsonAsync("/api/booking-costs", new { Year = 2026, BookingId = booking.Id, Amount = 50.0, Description = "Breakfast" });
        Assert.True(cost.IsSuccessStatusCode, await cost.Content.ReadAsStringAsync());
        return (booking.Id!, 2026);
    }

    private async Task<BillingDocumentDto> IssueAsync(string id)
    {
        var response = await _client.PostAsJsonAsync($"/api/billing/documents/{id}/issue", new BillingIssueRequest(id, "Desk"));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<BillingDocumentDto>(Json))!;
    }

    private sealed record IdName(string? Id, string? Name);

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _client.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, path + " " + (int)response.StatusCode + " " + text);
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }
}
