using System.Net;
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
public sealed class BillingFatturaPaApiTests : IAsyncLifetime
{
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        if (!string.IsNullOrWhiteSpace(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task FatturaPa_endpoint_is_404_when_inactive_and_returns_xml_and_dryrun_when_enabled_with_registration()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-billing-fpa-" + Guid.NewGuid().ToString("N"));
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

        // 1. Default config (FatturaPa disabled)
        await SaveConfigAsync(null);
        var doc = await SeedAndIssueInvoiceAsync();

        var disabledResp = await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa");
        Assert.Equal(HttpStatusCode.NotFound, disabledResp.StatusCode);

        // 2. Enabled with INVALID Partita IVA -> still 404 (inactive)
        await SaveConfigAsync(new FatturaPaSettingsDto(Enabled: true, PartitaIva: "01234567898", SdiRegistrationId: "SUBM70N"));
        var badPivaResp = await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa");
        Assert.Equal(HttpStatusCode.NotFound, badPivaResp.StatusCode);

        // 3. Enabled with valid Italian Partita IVA + SDI registration ID -> 200 XML + dry-run transmit
        await SaveConfigAsync(new FatturaPaSettingsDto(Enabled: true, PartitaIva: "01234567897", SdiRegistrationId: "SUBM70N", RegimeFiscale: "RF01"));
        var okResp = await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa");
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        Assert.Contains("xml", okResp.Content.Headers.ContentType?.MediaType ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IT01234567897_", okResp.Content.Headers.ContentDisposition?.FileName ?? "");
        var xml = await okResp.Content.ReadAsStringAsync();
        Assert.Contains("FatturaElettronica", xml);
        Assert.Contains("<TipoDocumento>TD01</TipoDocumento>", xml);

        var txResp = await _client.PostAsync($"/api/billing/documents/{doc.Id}/einvoice/fatturapa/transmit", null);
        Assert.Equal(HttpStatusCode.OK, txResp.StatusCode);
        var tx = await txResp.Content.ReadFromJsonAsync<EInvoiceTransmissionResult>(Json);
        Assert.NotNull(tx);
        Assert.False(tx!.Transmitted);
        Assert.True(tx.DryRun);
    }

    private async Task SaveConfigAsync(FatturaPaSettingsDto? fatturaPa)
    {
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2026,
            TimeZoneId = "UTC",
            FatturaPa = fatturaPa,
            Settings = new Dictionary<string, string>
            {
                ["HotelName"] = "Hotel Belvedere S.r.l.",
                ["HotelAddress"] = "Via Lago 1",
                ["HotelPostalCode"] = "22010",
                ["HotelCity"] = "Como",
                ["TaxPricing"] = "Exclusive",
                ["TaxRateStay"] = "10",
                ["CityTaxBasis"] = "RoomNight",
                ["CityTaxAmount"] = "2.50"
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    private async Task<BillingDocumentDto> SeedAndIssueInvoiceAsync()
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "FP-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Rossi", FirstName = "Mario", Language = "it", Nation = "IT" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = "2026-06-10",
            DepartureDate = "2026-06-12",
            Status = "Confirmed",
            ExpectedGuestCount = 1
        });
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026));
        return await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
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
