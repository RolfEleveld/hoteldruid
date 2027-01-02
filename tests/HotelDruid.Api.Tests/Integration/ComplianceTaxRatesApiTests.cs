using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class ComplianceTaxRatesApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed record IdOnly(string Id);

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "hd-taxrates-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Seed_rate_file_loads_with_verify_status_import_preview_refuses_invalid_and_historical_doc_keeps_old_rate()
    {
        // 1. Seeded Roma Capitale rate table loads from ComplianceSeedRates/IT.json with status "verify"
        var tables = await _client.GetFromJsonAsync<List<ComplianceTaxRateTable>>("/api/compliance/IT/rates", Json);
        Assert.NotNull(tables);
        var roma = Assert.Single(tables!, t => t.MunicipalityKey == "roma-capitale");
        Assert.Equal("verify", roma.Status);
        Assert.Contains("comune.roma.it", roma.SourceUrl);

        // Date-effective lookup via API
        var lookedUp = await _client.GetFromJsonAsync<ComplianceTaxRateLookupResult>(
            "/api/compliance/IT/rates/roma-capitale?asOfDate=2026-06-15&categoryCode=hotel-4", Json);
        Assert.Equal(7.50m, lookedUp!.Amount);
        Assert.Equal(10, lookedUp.MaxTaxableNights);

        // 2. Annual export (JSON & CSV)
        var exportJson = await _client.GetFromJsonAsync<ComplianceTaxRateBundle>("/api/compliance/IT/rates/export?format=json", Json);
        Assert.Contains(exportJson!.Tables, t => t.MunicipalityKey == "roma-capitale");
        Assert.Contains(exportJson!.Tables, t => t.MunicipalityKey == "it-vat");
        var exportCsv = await _client.GetStringAsync("/api/compliance/IT/rates/export?format=csv");
        Assert.Contains("roma-capitale", exportCsv);
        Assert.Contains("hotel-5", exportCsv);

        // 3. Import preview REFUSES invalid bundle (overlapping periods + negative amount) with HTTP 400
        var invalidBundle = new ComplianceTaxRateBundle
        {
            CountryCode = "IT",
            Tables =
            [
                new ComplianceTaxRateTable
                {
                    CountryCode = "IT",
                    MunicipalityKey = "roma-capitale",
                    MunicipalityName = "Roma Capitale",
                    Status = "verified",
                    FilingFrequency = "quarterly",
                    Periods =
                    [
                        new ComplianceTaxRatePeriod
                        {
                            EffectiveFrom = new DateOnly(2023, 10, 1),
                            EffectiveTo = null,
                            Rates = [new ComplianceTaxRateRule { CategoryCode = "hotel-4", Label = "4*", RateType = "fixed", Amount = -5m }]
                        },
                        new ComplianceTaxRatePeriod
                        {
                            EffectiveFrom = new DateOnly(2027, 1, 1),
                            EffectiveTo = null,
                            Rates = [new ComplianceTaxRateRule { CategoryCode = "hotel-4", Label = "4*", RateType = "fixed", Amount = 8.50m }]
                        }
                    ]
                }
            ]
        };
        var badPreview = await _client.PostAsJsonAsync("/api/compliance/IT/rates/import/preview", invalidBundle);
        Assert.Equal(HttpStatusCode.BadRequest, badPreview.StatusCode);
        var badBody = await badPreview.Content.ReadAsStringAsync();
        Assert.Contains("overlapping", badBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("negative", badBody, StringComparison.OrdinalIgnoreCase);

        // 4. Enable Italy pack for Roma Capitale (hotel-4), create a 2026 stay, generate 2026 Q2 declaration
        var cfg = new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2026,
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    CityTax = new ItalyCityTaxSettingsDto
                    {
                        Enabled = true,
                        MunicipalityName = "Roma Capitale",
                        CadastralCode = "H501",
                        ReportingPeriod = "quarterly",
                        MunicipalityRateKey = "roma-capitale",
                        StructureCategoryCode = "hotel-4"
                    }
                }
            }
        };
        (await _client.PutAsJsonAsync("/api/system/configuration", cfg)).EnsureSuccessStatusCode();

        var roomId = (await (await _client.PostAsJsonAsync("/api/rooms", new { name = "101", capacity = 2, hasBeds = "S" }))
            .Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;
        var guestId = (await (await _client.PostAsJsonAsync("/api/clients", new { lastName = "Verdi", firstName = "Anna", nation = "IT" }))
            .Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;
        (await _client.PostAsJsonAsync("/api/bookings", new
        {
            year = 2026, clientId = guestId, roomId,
            arrivalDate = "2026-05-01", departureDate = "2026-05-04",
            status = "checked-out", expectedGuestCount = 1
        })).EnsureSuccessStatusCode();

        var histGen = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/city-tax-periodic/generate",
            new CompliancePeriodRequest(new DateOnly(2026, 4, 1), new DateOnly(2026, 6, 30)));
        histGen.EnsureSuccessStatusCode();
        var histDoc = await histGen.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(Json);
        var histCsvBefore = await _client.GetStringAsync($"/api/compliance/IT/documents/{histDoc!.DocumentId}");
        Assert.Contains(",22.50,EUR", histCsvBefore); // 3 nights * €7.50 = €22.50

        // 5. Import a valid dated 2027 rate increase (€7.50 ends 2026-12-31, €9.00 starts 2027-01-01) -> preview shows diff, apply succeeds
        var updatedRoma = roma;
        updatedRoma.Status = "verified";
        updatedRoma.Periods[0].EffectiveTo = new DateOnly(2026, 12, 31);
        updatedRoma.Periods.Add(new ComplianceTaxRatePeriod
        {
            EffectiveFrom = new DateOnly(2027, 1, 1),
            EffectiveTo = null,
            LegalReference = "Hypothetical 2027 rate update",
            Rates = [new ComplianceTaxRateRule { CategoryCode = "hotel-4", Label = "Albergo 4 stelle", Stars = 4, RateType = "fixed", Amount = 9.00m, MaxTaxableNights = 10 }]
        });
        var validBundle = new ComplianceTaxRateBundle { CountryCode = "IT", Tables = [updatedRoma] };

        var previewResp = await _client.PostAsJsonAsync("/api/compliance/IT/rates/import/preview", validBundle);
        previewResp.EnsureSuccessStatusCode();
        var preview = await previewResp.Content.ReadFromJsonAsync<ComplianceTaxRateImportPreview>(Json);
        Assert.True(preview!.IsValid);
        Assert.Contains(preview.Changes, c => c.MunicipalityKey == "roma-capitale" && c.Action == "Updated");

        (await _client.PostAsJsonAsync("/api/compliance/IT/rates/import/apply", validBundle)).EnsureSuccessStatusCode();

        // Historical 2026 document STILL keeps €22.50, and 2026 lookup still returns €7.50 while 2027 returns €9.00
        var histCsvAfter = await _client.GetStringAsync($"/api/compliance/IT/documents/{histDoc.DocumentId}");
        Assert.Equal(histCsvBefore, histCsvAfter);
        var rate2026 = await _client.GetFromJsonAsync<ComplianceTaxRateLookupResult>(
            "/api/compliance/IT/rates/roma-capitale?asOfDate=2026-05-01&categoryCode=hotel-4", Json);
        var rate2027 = await _client.GetFromJsonAsync<ComplianceTaxRateLookupResult>(
            "/api/compliance/IT/rates/roma-capitale?asOfDate=2027-05-01&categoryCode=hotel-4", Json);
        Assert.Equal(7.50m, rate2026!.Amount);
        Assert.Equal(9.00m, rate2027!.Amount);
    }
}
