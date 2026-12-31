using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class BillingRecipientResolutionTests : IAsyncLifetime
{
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-billing-recip-" + Guid.NewGuid().ToString("N"));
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
            Settings = new Dictionary<string, string>
            {
                ["HotelName"] = "Hotel Belvedere",
                ["TaxPricing"] = "Exclusive",
                ["TaxRateStay"] = "10"
            }
        });
        Assert.True(save.IsSuccessStatusCode);
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Guest_is_payer_and_recipient_when_no_booker_or_explicit_recipient_and_empty_address_stays_empty()
    {
        var (roomId, _) = await SeedRoomAndTariffAsync();
        var guest = await PostAsync<IdName>("/api/clients", new { LastName = "Verdi", FirstName = "Anna", Language = "it" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026, ClientId = guest.Id, RoomId = roomId,
            ArrivalDate = "2026-06-10", DepartureDate = "2026-06-12", Status = "Confirmed", ExpectedGuestCount = 1
        });

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));

        Assert.Equal("Anna Verdi", issued.Payer?.Name);
        Assert.Null(issued.InvoiceRecipient);
        // Empty stays empty: no placeholder addresses invented on core invoices
        Assert.True(string.IsNullOrWhiteSpace(issued.Payer?.Street));
        Assert.True(string.IsNullOrWhiteSpace(issued.Payer?.PostalCode));
        Assert.True(string.IsNullOrWhiteSpace(issued.Payer?.City));
        Assert.True(string.IsNullOrWhiteSpace(issued.Payer?.Country));
        Assert.True(string.IsNullOrWhiteSpace(issued.Seller?.Street));
        Assert.True(string.IsNullOrWhiteSpace(issued.Seller?.PostalCode));
        Assert.True(string.IsNullOrWhiteSpace(issued.Seller?.City));
    }

    [Fact]
    public async Task Booker_is_invoiced_when_booker_exists_and_no_explicit_recipient_given()
    {
        var (roomId, _) = await SeedRoomAndTariffAsync();
        var guest = await PostAsync<IdName>("/api/clients", new { LastName = "Guest", FirstName = "Marco", Language = "it" });
        var booker = await PostAsync<IdName>("/api/clients", new
        {
            LastName = "Booker", FirstName = "Laura", Language = "it",
            Street = "Via Milano 5", PostalCode = "20100", City = "Milano", Nation = "IT"
        });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026, ClientId = guest.Id, BookerId = booker.Id, RoomId = roomId,
            ArrivalDate = "2026-06-10", DepartureDate = "2026-06-12", Status = "Confirmed", ExpectedGuestCount = 1
        });

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));

        Assert.Equal("Laura Booker", issued.Payer?.Name);
        Assert.Equal("Via Milano 5", issued.Payer?.Street);
        Assert.Equal("Milano", issued.Payer?.City);
    }

    [Fact]
    public async Task Contracted_ota_is_invoiced_when_booking_comes_from_ota_channel()
    {
        var (roomId, _) = await SeedRoomAndTariffAsync();
        var ota = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Channel,
            ChannelCode: "ExpediaCollect",
            Name: "Expedia Lodging Partner Services Sàrl",
            Street: "Rue du 31 Décembre 40",
            PostalCode: "1207",
            City: "Geneva",
            Country: "CH",
            VatNumber: "CHE115693622"));

        var guest = await PostAsync<IdName>("/api/clients", new { LastName = "Traveler", FirstName = "Sam", Language = "en" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026, ClientId = guest.Id, RoomId = roomId, Source = "ExpediaCollect",
            ArrivalDate = "2026-06-10", DepartureDate = "2026-06-12", Status = "Confirmed", ExpectedGuestCount = 1
        });

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));

        Assert.Equal(ota.Id, issued.PayerId);
        Assert.Equal("Expedia Lodging Partner Services Sàrl", issued.Payer?.Name);
        Assert.Equal("CH", issued.Payer?.Country);
    }

    [Fact]
    public async Task Explicit_invoice_recipient_overrides_booker_and_guest()
    {
        var (roomId, _) = await SeedRoomAndTariffAsync();
        var guest = await PostAsync<IdName>("/api/clients", new { LastName = "Stay", FirstName = "Giulia", Language = "it" });
        var booker = await PostAsync<IdName>("/api/clients", new { LastName = "Agency", FirstName = "Paolo", Language = "it" });
        var recipientPayer = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company,
            Name: "Explicit Recipient S.r.l.",
            Street: "Corso Italia 9",
            PostalCode: "22100",
            City: "Como",
            Country: "IT",
            VatNumber: "IT01234567897"));

        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026, ClientId = guest.Id, BookerId = booker.Id, RoomId = roomId,
            ArrivalDate = "2026-06-10", DepartureDate = "2026-06-12", Status = "Confirmed", ExpectedGuestCount = 1
        });

        var putParties = await _client.PutAsJsonAsync($"/api/billing/bookings/2026/{booking.Id}/parties", new BookingPartiesDto(
            [
                new BookingPartyDto(BookingPartyRole.Guest, guest.Id, null),
                new BookingPartyDto(BookingPartyRole.Booker, booker.Id, null),
                new BookingPartyDto(BookingPartyRole.Payer, guest.Id, null),
                new BookingPartyDto(BookingPartyRole.InvoiceRecipient, null, recipientPayer.Id)
            ],
            Derived: false));
        Assert.True(putParties.IsSuccessStatusCode, await putParties.Content.ReadAsStringAsync());

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));

        Assert.NotNull(issued.InvoiceRecipient);
        Assert.Equal("Explicit Recipient S.r.l.", issued.InvoiceRecipient!.Name);
        Assert.Equal("Corso Italia 9", issued.InvoiceRecipient.Street);
        Assert.Equal("Como", issued.InvoiceRecipient.City);
    }

    private async Task<(string RoomId, string TariffId)> SeedRoomAndTariffAsync()
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "RR-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode);
        return (room.Id, tariff.Id);
    }

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var resp = await _client.PostAsJsonAsync(url, body);
        Assert.True(resp.IsSuccessStatusCode, $"{url} -> {resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private sealed record IdName(string Id, string? Name = null);
    private sealed record BookingDto(string Id);
}
