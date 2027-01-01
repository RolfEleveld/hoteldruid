using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class GermanyComplianceApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed record IdOnly(string Id);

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
        _client?.Dispose();
        _factory?.Dispose();
        if (!string.IsNullOrWhiteSpace(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        await Task.CompletedTask;
    }

    private void Start(DateTime startUtc)
    {
        _root = Path.Combine(Path.GetTempPath(), "hd-compliance-de-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_root);
        _clock = new MutableBillingClock(startUtc);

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
    }

    private static SystemConfiguration BuildGermanyConfig() => new()
    {
        DefaultCurrency = "EUR",
        DefaultYear = 2027,
        CountryCode = "DE",
        BusinessEInvoice = true,
        Compliance = new CountryComplianceSettingsDto
        {
            Germany = new GermanyComplianceSettingsDto
            {
                Enabled = true,
                Meldeschein = new GermanyMeldescheinSettingsDto
                {
                    Enabled = true,
                    AccommodationName = "Hotel Lindenhof Berlin",
                    ElectronicProcedureEnabled = true
                },
                Beherbergungsstatistik = new GermanyBeherbergungsstatistikSettingsDto
                {
                    Enabled = true,
                    Channel = "estatistik-core",
                    ReportingNumber = "BE-0045412",
                    StateCode = "BE",
                    TotalBeds = 30,
                    TotalRooms = 25
                },
                EInvoice = new GermanyEInvoiceSettingsDto
                {
                    Enabled = true,
                    VatId = "DE123456789",
                    Profile = "xrechnung-cii"
                },
                CityTax = new GermanyCityTaxSettingsDto
                {
                    Enabled = true,
                    MunicipalityProfile = "berlin",
                    MunicipalityName = "Berlin",
                    TaxNumber = "29/123/45678",
                    ReportingPeriod = "quarterly",
                    TaxRatePercent = 7.5m
                }
            }
        }
    };

    [Fact]
    public async Task Germany_pack_is_inactive_by_default_and_invalid_config_returns_400()
    {
        Start(new DateTime(2027, 4, 10, 10, 0, 0, DateTimeKind.Utc));

        var packs = await _client.GetFromJsonAsync<List<CompliancePackSummaryDto>>("/api/compliance/packs", Json);
        Assert.Contains(packs!, p => p.CountryCode == "DE" && !p.PackEnabled);

        var genResp = await _client.PostAsJsonAsync("/api/compliance/DE/obligations/meldeschein/generate", new CompliancePeriodRequest());
        Assert.Equal(HttpStatusCode.NotFound, genResp.StatusCode);

        var wrongCountry = BuildGermanyConfig();
        wrongCountry.CountryCode = "IT";
        var bad1 = await _client.PutAsJsonAsync("/api/system/configuration", wrongCountry);
        Assert.Equal(HttpStatusCode.BadRequest, bad1.StatusCode);
    }

    [Fact]
    public async Task End_to_end_Germany_obligations_missing_field_refusal_generation_events_gdpr_and_1y_BMG_purge()
    {
        Start(new DateTime(2027, 4, 10, 14, 0, 0, DateTimeKind.Utc));
        var putCfg = await _client.PutAsJsonAsync("/api/system/configuration", BuildGermanyConfig());
        Assert.True(putCfg.IsSuccessStatusCode, await putCfg.Content.ReadAsStringAsync());

        // Event types include compliance.de.*
        var eventTypes = await _client.GetFromJsonAsync<List<EventTypeDescriptor>>("/api/events/types", Json);
        Assert.Contains(eventTypes!, e => e.EventType == "compliance.de.document_generated");

        var roomResp = await _client.PostAsJsonAsync("/api/rooms", new { name = "101", capacity = 2, hasBeds = "S" });
        roomResp.EnsureSuccessStatusCode();
        var roomId = (await roomResp.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

        // Incomplete foreign guest -> Meldeschein must refuse with 400
        var guestResp = await _client.PostAsJsonAsync("/api/clients", new
        {
            lastName = "Dupont",
            firstName = "Camille",
            nationality = "FR"
        });
        guestResp.EnsureSuccessStatusCode();
        var guestId = (await guestResp.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

        var bookingResp = await _client.PostAsJsonAsync("/api/bookings", new
        {
            year = 2027,
            clientId = guestId,
            roomId,
            arrivalDate = "2027-04-10",
            departureDate = "2027-04-12",
            status = "confirmed",
            expectedGuestCount = 1
        });
        bookingResp.EnsureSuccessStatusCode();

        var refused = await _client.PostAsJsonAsync("/api/compliance/DE/obligations/meldeschein/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10)));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("de.meldeschein.address", await refused.Content.ReadAsStringAsync());

        // Complete guest data
        var update = await _client.PutAsJsonAsync($"/api/clients/{guestId}", new
        {
            lastName = "Dupont",
            firstName = "Camille",
            dateOfBirth = "1990-06-15",
            nationality = "FR",
            nation = "FR",
            city = "Paris",
            documentNumber = "20AB12345",
            complianceFields = new Dictionary<string, string>
            {
                ["de.meldeschein.address"] = "Rue de Rivoli 12, 75001",
                ["de.meldeschein.mode"] = "electronic-sca",
                ["de.meldeschein.paymentRef"] = "SCA-REF-001",
                ["de.cityTax.exemptionCode"] = "BERUFLICH"
            }
        });
        update.EnsureSuccessStatusCode();

        // Generate Meldeschein, Beherbergungsstatistik, City Tax, and run-due
        var meldeResp = await _client.PostAsJsonAsync("/api/compliance/DE/obligations/meldeschein/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10)));
        Assert.True(meldeResp.IsSuccessStatusCode, await meldeResp.Content.ReadAsStringAsync());
        var meldeDoc = await meldeResp.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(Json);
        Assert.Equal("de-bmg-meldeschein-xml", meldeDoc!.Format);
        var meldeXml = await _client.GetStringAsync($"/api/compliance/DE/documents/{meldeDoc.DocumentId}");
        Assert.Contains("20AB12345", meldeXml);
        XDocument.Parse(meldeXml);

        var statResp = await _client.PostAsJsonAsync("/api/compliance/DE/obligations/beherbergungsstatistik/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30)));
        Assert.True(statResp.IsSuccessStatusCode, await statResp.Content.ReadAsStringAsync());

        var taxResp = await _client.PostAsJsonAsync("/api/compliance/DE/obligations/city-tax-de/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 4, 1), new DateOnly(2027, 6, 30)));
        Assert.True(taxResp.IsSuccessStatusCode, await taxResp.Content.ReadAsStringAsync());

        var runDueResp = await _client.PostAsJsonAsync("/api/compliance/DE/run-due", new ComplianceRunDueRequest(new DateOnly(2027, 4, 10)));
        Assert.True(runDueResp.IsSuccessStatusCode, await runDueResp.Content.ReadAsStringAsync());

        // GDPR JSON & CSV export include compliance fields and Meldeschein record
        var gdprJson = await _client.GetStringAsync($"/api/privacy/subjects/client:{guestId}/export?format=json");
        Assert.Contains("de.meldeschein.address", gdprJson);
        Assert.Contains("20AB12345", gdprJson);

        var zipBytes = await _client.GetByteArrayAsync($"/api/privacy/subjects/client:{guestId}/export?format=csv");
        using (var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
        {
            Assert.NotNull(zip.GetEntry("compliance_fields.csv"));
            Assert.NotNull(zip.GetEntry("compliance_documents.csv"));
        }

        // Within 1 year of departure (2027-04-12 -> 2028-04-12), BMG Meldeschein is retained on erasure
        var eraseEarly = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{guestId}/erase", new { confirm = true });
        eraseEarly.EnsureSuccessStatusCode();
        var meldePath = Path.Combine(_root, "compliance", "DE", "meldeschein", meldeDoc.DocumentId + ".payload");
        Assert.True(File.Exists(meldePath));

        // After 1 year from departure (2028-04-13), on-demand maintenance purges expired Meldeschein even after pack is disabled
        await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 });
        _clock.UtcNow = new DateTime(2028, 4, 13, 12, 0, 0, DateTimeKind.Utc);
        var maintenance = _factory.Services.GetRequiredService<DataMaintenanceService>();
        await maintenance.RunAsync(new MaintenanceRunRequest(DryRun: false, IncludeIndexAndCacheValidation: false));
        Assert.False(File.Exists(meldePath));
    }
}
