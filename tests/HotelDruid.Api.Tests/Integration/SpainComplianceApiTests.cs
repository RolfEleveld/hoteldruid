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
public sealed class SpainComplianceApiTests : IAsyncLifetime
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
        _root = Path.Combine(Path.GetTempPath(), "hd-compliance-es-" + Guid.NewGuid().ToString("N")[..10]);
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

    [Fact]
    public async Task End_to_end_Spain_pack_seed_rates_SES_INE_VeriFactu_IEET_GDPR_and_3y_RD933_purge()
    {
        Start(new DateTime(2027, 6, 1, 14, 0, 0, DateTimeKind.Utc));

        // Seeded Spain rate tables load from ComplianceSeedRates/ES.json with status "verify"
        var esRates = await _client.GetFromJsonAsync<List<ComplianceTaxRateTable>>("/api/compliance/ES/rates", Json);
        Assert.Contains(esRates!, r => r.MunicipalityKey == "catalonia-ieet" && r.Status == "verify");
        Assert.Contains(esRates!, r => r.MunicipalityKey == "balearic-its" && r.Status == "verify");

        var cfg = new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2027,
            CountryCode = "ES",
            Compliance = new CountryComplianceSettingsDto
            {
                Spain = new SpainComplianceSettingsDto
                {
                    Enabled = true,
                    Hospedajes = new SpainHospedajesSettingsDto
                    {
                        Enabled = true,
                        Channel = "ses-hospedajes",
                        LandlordCode = "ARR-000123",
                        EstablishmentCode = "EST-08001",
                        CommunicationType = "PV"
                    },
                    IneEoh = new SpainIneEohSettingsDto
                    {
                        Enabled = true,
                        EstablishmentOrderNumber = "08019001",
                        InformantEmail = "stats@hotel-barcelona.example",
                        ProvinceCode = "08",
                        TotalRooms = 30,
                        TotalBeds = 60
                    },
                    VeriFactu = new SpainVeriFactuSettingsDto
                    {
                        Enabled = true,
                        IssuerNif = "B12345678",
                        IssuerName = "Hotel Barcelona SL",
                        Mode = "verifactu"
                    },
                    TouristTax = new SpainTouristTaxSettingsDto
                    {
                        Enabled = true,
                        RegionProfile = "catalonia-ieet",
                        TourismRegistryNumber = "HB-004321",
                        MunicipalityName = "Barcelona",
                        ReportingPeriod = "semiannual"
                    }
                }
            }
        };
        (await _client.PutAsJsonAsync("/api/system/configuration", cfg)).EnsureSuccessStatusCode();

        var roomId = (await (await _client.PostAsJsonAsync("/api/rooms", new { name = "101", capacity = 2, hasBeds = "S" }))
            .Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;
        var guestId = (await (await _client.PostAsJsonAsync("/api/clients", new
        {
            lastName = "García",
            firstName = "Lucía",
            gender = "M",
            dateOfBirth = "1991-05-10",
            nationality = "ES",
            nation = "ES",
            city = "Madrid",
            documentType = "NIF",
            documentNumber = "12345678Z",
            complianceFields = new Dictionary<string, string>
            {
                ["es.hospedajes.secondSurname"] = "López",
                ["es.hospedajes.streetAddress"] = "Calle Mayor 10",
                ["es.hospedajes.postalCode"] = "28013",
                ["es.hospedajes.contact"] = "lucia@example.es",
                ["es.hospedajes.paymentMethod"] = "TARJT"
            }
        })).Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

        (await _client.PostAsJsonAsync("/api/bookings", new
        {
            year = 2027, clientId = guestId, roomId,
            arrivalDate = "2027-06-01", departureDate = "2027-06-04",
            status = "confirmed", expectedGuestCount = 1
        })).EnsureSuccessStatusCode();

        // Generate all 4 obligations + run-due
        var sesResp = await _client.PostAsJsonAsync("/api/compliance/ES/obligations/hospedajes-es/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 1)));
        Assert.True(sesResp.IsSuccessStatusCode, await sesResp.Content.ReadAsStringAsync());
        var sesDoc = await sesResp.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(Json);
        XDocument.Parse(await _client.GetStringAsync($"/api/compliance/ES/documents/{sesDoc!.DocumentId}"));

        (await _client.PostAsJsonAsync("/api/compliance/ES/obligations/ine-eoh/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 30)))).EnsureSuccessStatusCode();

        var vfResp = await _client.PostAsJsonAsync("/api/compliance/ES/obligations/verifactu-es/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 30)));
        Assert.True(vfResp.IsSuccessStatusCode, await vfResp.Content.ReadAsStringAsync());

        (await _client.PostAsJsonAsync("/api/compliance/ES/obligations/tourist-tax-es/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 4, 1), new DateOnly(2027, 9, 30)))).EnsureSuccessStatusCode();

        // GDPR export includes Spanish compliance fields
        var gdprJson = await _client.GetStringAsync($"/api/privacy/subjects/client:{guestId}/export?format=json");
        Assert.Contains("es.hospedajes.paymentMethod", gdprJson);

        // Within 3 years of departure (2027-06-04 -> 2030-06-04), RD 933/2021 retains SES.HOSPEDAJES document on erasure
        (await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{guestId}/erase", new { confirm = true })).EnsureSuccessStatusCode();
        var sesPath = Path.Combine(_root, "compliance", "ES", "hospedajes-es", sesDoc.DocumentId + ".payload");
        Assert.True(File.Exists(sesPath));

        // After 3 years (2030-06-05), on-demand maintenance purges expired RD 933/2021 document even after pack disabled
        await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 });
        _clock.UtcNow = new DateTime(2030, 6, 5, 12, 0, 0, DateTimeKind.Utc);
        var maintenance = _factory.Services.GetRequiredService<DataMaintenanceService>();
        await maintenance.RunAsync(new MaintenanceRunRequest(DryRun: false, IncludeIndexAndCacheValidation: false));
        Assert.False(File.Exists(sesPath));
    }
}
