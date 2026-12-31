using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Api.Tests.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class BillingApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-billing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(new FixedBillingClock(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc)));
            });
        });
        _client = _factory.CreateClient();
        return Task.CompletedTask;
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
    public async Task Draft_issue_render_and_einvoice_follow_the_booking_folio()
    {
        var stay = await SeedStayAsync();
        var draftResponse = await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice));
        Assert.Equal(HttpStatusCode.Created, draftResponse.StatusCode);
        var draft = await draftResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(BillingDocumentState.Draft, draft!.State);
        Assert.True(draft.GrossTotal > 0);
        Assert.NotEmpty(draft.Lines!);
        Assert.NotEmpty(draft.TaxBreakdown!);

        var issuedResponse = await _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Api Clerk"));
        Assert.Equal(HttpStatusCode.OK, issuedResponse.StatusCode);
        var issued = await issuedResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(BillingDocumentState.Issued, issued!.State);
        Assert.False(string.IsNullOrWhiteSpace(issued.Number));
        Assert.Equal("Api Clerk", issued.IssuedBy);

        var retry = await _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Api Clerk"));
        var again = await retry.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(issued.Number, again!.Number);

        var edit = await _client.PutAsJsonAsync($"/api/billing/documents/{draft.Id}", issued);
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);

        var html = await _client.GetAsync($"/api/billing/documents/{draft.Id}/render?format=html");
        Assert.Equal(HttpStatusCode.OK, html.StatusCode);
        var page = await html.Content.ReadAsStringAsync();
        Assert.Contains(issued.Number!, page);

        var xml = await _client.GetAsync($"/api/billing/documents/{draft.Id}/render?format=einvoice");
        Assert.Equal(HttpStatusCode.OK, xml.StatusCode);
        var body = await xml.Content.ReadAsStringAsync();
        Assert.Contains("CrossIndustryInvoice", body);
        Assert.Contains(issued.Number!, body);

        var listed = await _client.GetFromJsonAsync<List<BillingDocumentDto>>($"/api/billing/documents?bookingId={stay.BookingId}&year={stay.Year}", Json);
        Assert.Contains(listed!, row => row.Id == issued.Id && row.State == BillingDocumentState.Issued);

        var finance = await _client.GetFromJsonAsync<BookingFinanceSummaryDto>($"/api/bookings/{stay.Year}/{stay.BookingId}/finance", Json);
        Assert.Equal(stay.ChargesTotal, finance!.ChargesTotal);

        var ledger = await _client.GetFromJsonAsync<List<LedgerLineDto>>($"/api/ledger/lines?from=2026-01-01&to=2026-12-31&bookingId={stay.BookingId}", Json);
        Assert.Contains(ledger!, line => string.Equals(line.EntryType, "billing_invoice", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Saving_a_booking_keeps_its_party_roles()
    {
        var stay = await SeedStayAsync();
        var booking = await _client.GetFromJsonAsync<BookingDto>($"/api/bookings/{stay.Year}/{stay.BookingId}", Json);
        var saved = await _client.PutAsJsonAsync($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/parties", new BookingPartiesDto(
        [
            new(BookingPartyRole.Guest, booking!.ClientId),
            new(BookingPartyRole.Payer, booking.ClientId)
        ]));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        booking = booking with { Notes = "Desk save" };
        var update = await _client.PutAsJsonAsync($"/api/bookings/{stay.Year}/{stay.BookingId}", booking);
        Assert.True(update.IsSuccessStatusCode, await update.Content.ReadAsStringAsync());

        var parties = await _client.GetFromJsonAsync<BookingPartiesDto>($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/parties", Json);
        Assert.False(parties!.Derived);
        Assert.Contains(parties.Parties!, party => party.Role == BookingPartyRole.Payer && party.ClientId == booking.ClientId);

        var other = await PostAsync<RoomDto>("/api/rooms", new { Name = "Move-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var moved = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.BookingId}/move", new BookingMoveRequest(new DateOnly(2026, 6, 11), other.Id, "Move", null));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        var continued = await moved.Content.ReadFromJsonAsync<BookingDto>(Json);
        var continuedParties = await _client.GetFromJsonAsync<BookingPartiesDto>($"/api/billing/bookings/{continued!.Year}/{continued.Id}/parties", Json);
        Assert.False(continuedParties!.Derived);
        Assert.Contains(continuedParties.Parties!, party => party.Role == BookingPartyRole.Payer && party.ClientId == booking.ClientId);
    }

    [Fact]
    public async Task Company_payer_keeps_country_tax_ids()
    {
        var created = await _client.PostAsJsonAsync("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company,
            Name: "Acme GmbH",
            Country: "DE",
            VatNumber: "DE123",
            Language: "de",
            Currency: "EUR"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var payer = await created.Content.ReadFromJsonAsync<BillingPayerDto>(Json);
        Assert.Equal("Acme GmbH", payer!.Name);
        Assert.Equal("de", payer.Language);

        var italian = await _client.PostAsJsonAsync("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.TravelAgency,
            Name: "Agenzia",
            Country: "IT",
            CodiceFiscale: "RSSMRA80A01H501U",
            SdiCode: "ABCDEFG",
            Pec: "agenzia@pec.example",
            Language: "it"));
        var agency = await italian.Content.ReadFromJsonAsync<BillingPayerDto>(Json);
        Assert.Equal("ABCDEFG", agency!.SdiCode);

        var spanish = await _client.PostAsJsonAsync("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Channel,
            Name: "OTA",
            ChannelCode: "booking.com",
            Country: "ES",
            Nif: "B12345678",
            Language: "es"));
        var channel = await spanish.Content.ReadFromJsonAsync<BillingPayerDto>(Json);
        Assert.Equal("B12345678", channel!.Nif);
    }

    private async Task<(string BookingId, int Year, decimal ChargesTotal)> SeedStayAsync()
    {
        var room = await PostAsync<RoomDto>("/api/rooms", new { Name = "Bill-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<TariffCreated>("/api/tariffs", new
        {
            Year = 2026,
            Name = "Rack " + room.Id,
            ApplicabilityMode = "AnyDay",
            PricePerNight = 100.0,
            IsActive = true
        });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<ClientCreated>("/api/clients", new { LastName = "Bill", FirstName = "Guest", Language = "en", Nation = "IT" });
        var year = 2026;
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = year,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = "2026-06-10",
            DepartureDate = "2026-06-12",
            Status = "Confirmed",
            ExpectedGuestCount = 1
        });
        var cost = await _client.PostAsJsonAsync("/api/booking-costs", new { Year = year, BookingId = booking.Id, Amount = 20.0, Description = "Breakfast" });
        Assert.True(cost.IsSuccessStatusCode, await cost.Content.ReadAsStringAsync());
        var finance = await _client.GetFromJsonAsync<BookingFinanceSummaryDto>($"/api/bookings/{year}/{booking.Id}/finance", Json);
        Assert.True((finance?.ChargesTotal ?? 0) > 0, "The seeded stay needs charges on the folio.");
        return (booking.Id!, year, finance!.ChargesTotal);
    }

    private sealed record TariffCreated(string? Id, string? Name);
    private sealed record ClientCreated(string? Id);

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _client.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, path + " " + (int)response.StatusCode + " " + text);
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }
}
