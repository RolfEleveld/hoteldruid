using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

/// <summary>
/// ZUGFeRD PDF/A-3b is contributed by the German compliance pack and is only available while that pack is enabled.
/// </summary>
[Collection("Sequential")]
public sealed class ZugferdPackGatingApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-zugferd-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        await Task.CompletedTask;
    }

    private static SystemConfiguration GermanyConfig(bool packEnabled, string profile) => new()
    {
        DefaultCurrency = "EUR",
        CountryCode = "DE",
        BusinessEInvoice = true,
        Compliance = new CountryComplianceSettingsDto
        {
            Germany = new GermanyComplianceSettingsDto
            {
                Enabled = packEnabled,
                EInvoice = new GermanyEInvoiceSettingsDto
                {
                    Enabled = true,
                    VatId = "DE123456789",
                    Profile = profile,
                    SellerContactName = "Rezeption",
                    SellerContactPhone = "+49 30 123456",
                    SellerContactEmail = "billing@example.de"
                }
            }
        }
    };

    private async Task<string> IssueInvoiceAsync()
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "Zug-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Zugferd", FirstName = "Guest", Language = "de", Nation = "DE" });
        var booking = await PostAsync<IdName>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = "2026-06-10",
            DepartureDate = "2026-06-12",
            Status = "Confirmed",
            ExpectedGuestCount = 1
        });
        var draftResponse = await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026, Type: BillingDocumentType.Invoice));
        Assert.Equal(HttpStatusCode.Created, draftResponse.StatusCode);
        var draft = await draftResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var issued = await _client.PostAsJsonAsync($"/api/billing/documents/{draft!.Id}/issue", new BillingIssueRequest(draft.Id, "Api Clerk"));
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        return draft.Id!;
    }

    private sealed record IdName(string? Id);

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _client.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, path + " " + (int)response.StatusCode + " " + text);
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    [Fact]
    public async Task Zugferd_requires_the_enabled_German_pack_and_is_rendered_by_it_when_enabled()
    {
        var id = await IssueInvoiceAsync();

        // Default configuration: no country pack enabled.
        var off = await _client.GetAsync($"/api/billing/documents/{id}/render?format=zugferd");
        Assert.Equal(HttpStatusCode.BadRequest, off.StatusCode);
        Assert.Contains("German compliance pack, which is not enabled", await off.Content.ReadAsStringAsync());

        // The ZUGFeRD profile cannot be selected while the pack is disabled.
        var rejected = await _client.PutAsJsonAsync("/api/system/configuration", GermanyConfig(packEnabled: false, profile: "zugferd-en16931"));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("requires the Germany compliance pack to be enabled", await rejected.Content.ReadAsStringAsync());

        var disabled = await _client.PutAsJsonAsync("/api/system/configuration", GermanyConfig(packEnabled: false, profile: "xrechnung-cii"));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var stillOff = await _client.GetAsync($"/api/billing/documents/{id}/render?format=zugferd");
        Assert.Equal(HttpStatusCode.BadRequest, stillOff.StatusCode);

        // Pack enabled with the ZUGFeRD profile: format=einvoice and format=zugferd both return the pack's PDF.
        var enabled = await _client.PutAsJsonAsync("/api/system/configuration", GermanyConfig(packEnabled: true, profile: "zugferd-en16931"));
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        foreach (var format in new[] { "zugferd", "einvoice" })
        {
            var pdf = await _client.GetAsync($"/api/billing/documents/{id}/render?format={format}");
            Assert.True(pdf.StatusCode == HttpStatusCode.OK, format + ": " + await pdf.Content.ReadAsStringAsync());
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            var bytes = await pdf.Content.ReadAsByteArrayAsync();
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        }

        // Disabling the pack again makes format=zugferd unavailable and format=einvoice fall back to XML.
        var disable = GermanyConfig(packEnabled: true, profile: "zugferd-en16931");
        disable.Compliance!.Germany!.Enabled = false;
        disable.Compliance.Germany.EInvoice!.Profile = "xrechnung-cii";
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync("/api/system/configuration", disable)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"/api/billing/documents/{id}/render?format=zugferd")).StatusCode);
        var xml = await _client.GetAsync($"/api/billing/documents/{id}/render?format=einvoice");
        Assert.Equal(HttpStatusCode.OK, xml.StatusCode);
        Assert.Contains("CrossIndustryInvoice", await xml.Content.ReadAsStringAsync());
    }
}
