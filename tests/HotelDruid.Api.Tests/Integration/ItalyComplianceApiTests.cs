using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed partial class ItalyComplianceApiTests : IAsyncLifetime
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
        _root = Path.Combine(Path.GetTempPath(), "hd-compliance-it-" + Guid.NewGuid().ToString("N")[..10]);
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

    private static SystemConfiguration BuildItalyConfig(bool alloggiati = true, bool istat = true, bool cityTax = true) => new()
    {
        DefaultCurrency = "EUR",
        DefaultYear = 2027,
        CountryCode = "IT",
        Compliance = new CountryComplianceSettingsDto
        {
            Italy = new ItalyComplianceSettingsDto
            {
                Enabled = true,
                AlloggiatiWeb = new AlloggiatiWebSettingsDto
                {
                    Enabled = alloggiati,
                    StructureCode = "MI-00123",
                    Username = "MI001234",
                    QuesturaProvince = "MI",
                    DryRunOnly = true
                },
                Istat = new IstatStatisticsSettingsDto
                {
                    Enabled = istat,
                    RegionalChannel = "ross1000",
                    StructureCode = "015146-ALB-00123",
                    TotalRooms = 8,
                    TotalBeds = 16
                },
                CityTax = new ItalyCityTaxSettingsDto
                {
                    Enabled = cityTax,
                    MunicipalityName = "Milano",
                    MunicipalityProvince = "MI",
                    CadastralCode = "F205",
                    ReportingPeriod = "quarterly",
                    TaxPayerFiscalCode = "01234567897",
                    ManagerLegalName = "Albergo Milano S.r.l.",
                    ManagerEmail = "info@albergomilano.it",
                    ManagerPhone = "0212345678",
                    Street = "Via Roma",
                    StreetNumber = "10",
                    PostalCode = "20121",
                    AtecoCode = "551000"
                }
            }
        }
    };

    [Fact]
    public async Task Pack_is_inactive_by_default_returns_404_and_adds_no_timers()
    {
        Start(new DateTime(2027, 3, 15, 10, 0, 0, DateTimeKind.Utc));

        // No timers or background compliance services
        var hosted = _factory.Services.GetServices<IHostedService>()
            .Select(h => h.GetType().Name)
            .ToList();
        Assert.DoesNotContain(hosted, name => name.Contains("Compliance", StringComparison.OrdinalIgnoreCase));

        // Packs list shows IT disabled
        var packs = await _client.GetFromJsonAsync<List<CompliancePackSummaryDto>>("/api/compliance/packs", Json);
        Assert.NotNull(packs);
        var italy = Assert.Single(packs!, p => p.CountryCode == "IT");
        Assert.False(italy.PackEnabled);

        // Active guest fields empty while disabled
        var fields = await _client.GetFromJsonAsync<List<ComplianceFieldRequirement>>("/api/compliance/active-fields", Json);
        Assert.NotNull(fields);
        Assert.Empty(fields!);

        // Generation refused with 404 while disabled
        var genResp = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/alloggiati-web/generate", new CompliancePeriodRequest());
        Assert.Equal(HttpStatusCode.NotFound, genResp.StatusCode);

        // Event types do not expose compliance.it.* while disabled
        var eventTypes = await _client.GetFromJsonAsync<List<EventTypeDescriptor>>("/api/events/types", Json);
        Assert.NotNull(eventTypes);
        Assert.DoesNotContain(eventTypes!, e => e.EventType.StartsWith("compliance.it.", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Invalid_Italy_configuration_is_refused_with_400()
    {
        Start(new DateTime(2027, 3, 15, 10, 0, 0, DateTimeKind.Utc));

        // Wrong country code
        var wrongCountry = BuildItalyConfig();
        wrongCountry.CountryCode = "DE";
        var resp1 = await _client.PutAsJsonAsync("/api/system/configuration", wrongCountry);
        Assert.Equal(HttpStatusCode.BadRequest, resp1.StatusCode);

        // Missing Alloggiati StructureCode
        var missingCode = BuildItalyConfig();
        missingCode.Compliance!.Italy!.AlloggiatiWeb!.StructureCode = "";
        var resp2 = await _client.PutAsJsonAsync("/api/system/configuration", missingCode);
        Assert.Equal(HttpStatusCode.BadRequest, resp2.StatusCode);
    }

    [Fact]
    public async Task End_to_end_Italy_obligations_missing_field_refusal_generation_download_events_and_run_due()
    {
        Start(new DateTime(2027, 3, 15, 14, 0, 0, DateTimeKind.Utc));

        // 1. Enable Italy pack
        var putCfg = await _client.PutAsJsonAsync("/api/system/configuration", BuildItalyConfig());
        Assert.True(putCfg.IsSuccessStatusCode, await putCfg.Content.ReadAsStringAsync());

        // Active guest fields now include Italy compliance fields
        var activeFields = await _client.GetFromJsonAsync<List<ComplianceFieldRequirement>>("/api/compliance/active-fields", Json);
        Assert.NotNull(activeFields);
        Assert.Contains(activeFields!, f => f.FieldKey == "it.alloggiati.guestRole");
        Assert.Contains(activeFields!, f => f.FieldKey == "it.cityTax.exemptionCode");

        // Event types now include compliance.it.*
        var eventTypes = await _client.GetFromJsonAsync<List<EventTypeDescriptor>>("/api/events/types", Json);
        Assert.Contains(eventTypes!, e => e.EventType == "compliance.it.document_generated");

        // 2. Create room, incomplete guest, and booking arriving 2027-03-15
        var roomResp = await _client.PostAsJsonAsync("/api/rooms", new { name = "101", capacity = 2, hasBeds = "S" });
        roomResp.EnsureSuccessStatusCode();
        var roomId = (await roomResp.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

        var badClientResp = await _client.PostAsJsonAsync("/api/clients", new
        {
            lastName = "Verdi",
            firstName = "Giuseppe"
            // Missing gender, DOB, Alloggiati codes, residence
        });
        badClientResp.EnsureSuccessStatusCode();
        var clientId = (await badClientResp.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

        var bookingResp = await _client.PostAsJsonAsync("/api/bookings", new
        {
            year = 2027,
            clientId,
            roomId,
            arrivalDate = "2027-03-15",
            departureDate = "2027-03-17",
            status = "confirmed",
            expectedGuestCount = 1
        });
        bookingResp.EnsureSuccessStatusCode();

        // 3. Alloggiati Web generation must refuse with HTTP 400 and list missing fields
        var refused = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/alloggiati-web/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 3, 15), new DateOnly(2027, 3, 15)));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var refusedBody = await refused.Content.ReadAsStringAsync();
        Assert.Contains("missingItems", refusedBody);
        Assert.Contains("it.alloggiati.guestRole", refusedBody);

        // 4. Fill in complete Italy compliance fields on guest
        var updateClient = await _client.PutAsJsonAsync($"/api/clients/{clientId}", new
        {
            lastName = "Verdi",
            firstName = "Giuseppe",
            gender = "M",
            dateOfBirth = "1980-10-10",
            birthCity = "Parma",
            birthRegion = "PR",
            birthNation = "IT",
            nationality = "IT",
            nation = "IT",
            region = "PR",
            city = "Parma",
            documentType = "ID",
            documentNumber = "AX998877",
            complianceFields = new Dictionary<string, string>
            {
                ["it.alloggiati.guestRole"] = "16",
                ["it.alloggiati.birthNationCode"] = "100000100",
                ["it.alloggiati.birthPlaceCode"] = "408034027",
                ["it.alloggiati.citizenshipCode"] = "100000100",
                ["it.alloggiati.documentTypeCode"] = "IDENT",
                ["it.alloggiati.documentIssuePlaceCode"] = "408034027",
                ["it.istat.residenceMunicipalityCode"] = "408034027",
                ["it.istat.tourismType"] = "Culturale",
                ["it.istat.transport"] = "Auto"
            }
        });
        updateClient.EnsureSuccessStatusCode();

        // 5. Generate Alloggiati Web -> 200 OK, exact 168-char file stored and downloadable
        var genAlloggiati = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/alloggiati-web/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 3, 15), new DateOnly(2027, 3, 15)));
        Assert.True(genAlloggiati.IsSuccessStatusCode, await genAlloggiati.Content.ReadAsStringAsync());
        var docRecord = await genAlloggiati.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(Json);
        Assert.NotNull(docRecord);
        Assert.True(docRecord!.DryRun);
        Assert.Equal(1, docRecord.RecordCount);

        // Download document and verify 168-char length
        var downloadResp = await _client.GetAsync($"/api/compliance/IT/documents/{docRecord.DocumentId}");
        downloadResp.EnsureSuccessStatusCode();
        var fileText = await downloadResp.Content.ReadAsStringAsync();
        var lines = fileText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        Assert.Equal(168, lines[0].Length);
        Assert.Contains("VERDI", lines[0]);

        // List documents shows history
        var docs = await _client.GetFromJsonAsync<List<ComplianceDocumentRecord>>("/api/compliance/IT/documents", Json);
        Assert.NotNull(docs);
        Assert.Contains(docs!, d => d.DocumentId == docRecord.DocumentId);

        // Generate ISTAT Ross1000 XML & City Tax Periodic & Annual MEF
        var genIstat = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/istat-statistics/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 31)));
        Assert.True(genIstat.IsSuccessStatusCode, await genIstat.Content.ReadAsStringAsync());

        var genCityTaxPeriodic = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/city-tax-periodic/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 1, 1), new DateOnly(2027, 3, 31)));
        Assert.True(genCityTaxPeriodic.IsSuccessStatusCode, await genCityTaxPeriodic.Content.ReadAsStringAsync());

        var genCityTaxAnnual = await _client.PostAsJsonAsync("/api/compliance/IT/obligations/city-tax-annual/generate",
            new CompliancePeriodRequest(new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)));
        Assert.True(genCityTaxAnnual.IsSuccessStatusCode, await genCityTaxAnnual.Content.ReadAsStringAsync());
        var annualDoc = await genCityTaxAnnual.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(Json);
        Assert.Equal("italy-mef-city-tax-annual-fixed-1900", annualDoc!.Format);
        var annualText = await _client.GetStringAsync($"/api/compliance/IT/documents/{annualDoc.DocumentId}");
        Assert.Equal(6 * 1900, annualText.Length);

        // One-shot run-due endpoint works without timers
        var runDueResp = await _client.PostAsJsonAsync("/api/compliance/IT/run-due", new ComplianceRunDueRequest(new DateOnly(2027, 3, 15)));
        Assert.True(runDueResp.IsSuccessStatusCode, await runDueResp.Content.ReadAsStringAsync());
        var runDue = await runDueResp.Content.ReadFromJsonAsync<ComplianceRunDueResult>(Json);
        Assert.NotNull(runDue);
        Assert.Equal("IT", runDue!.CountryCode);
        Assert.True(runDue.Results.Count >= 4);

        // Verify pub/sub event was emitted
        var eventsResp = await _client.GetStringAsync("/api/events?type=compliance.it.document_generated");
        Assert.Contains("compliance.it.document_generated", eventsResp);
    }

    [Fact]
    public async Task Gdpr_export_and_erasure_cover_collected_Italy_compliance_fields()
    {
        Start(new DateTime(2027, 6, 1, 12, 0, 0, DateTimeKind.Utc));

        // Create guest with Italy compliance fields (no stays, so erasure is immediate)
        var createResp = await _client.PostAsJsonAsync("/api/clients", new
        {
            lastName = "Neri",
            firstName = "Chiara",
            gender = "F",
            dateOfBirth = "1992-08-20",
            complianceFields = new Dictionary<string, string>
            {
                ["it.alloggiati.guestRole"] = "16",
                ["it.alloggiati.citizenshipCode"] = "100000100",
                ["it.cityTax.exemptionCode"] = "RESIDENTE"
            }
        });
        createResp.EnsureSuccessStatusCode();
        var createJson = await createResp.Content.ReadAsStringAsync();
        Assert.Contains("it.alloggiati.guestRole", createJson);
        var clientId = JsonSerializer.Deserialize<IdOnly>(createJson, Json)!.Id;

        // 1. GDPR export must include ComplianceFields
        var exportResp = await _client.GetAsync($"/api/privacy/subjects/client:{clientId}/export?format=json");
        exportResp.EnsureSuccessStatusCode();
        var exportJson = await exportResp.Content.ReadAsStringAsync();
        Assert.Contains("it.alloggiati.guestRole", exportJson);
        Assert.Contains("RESIDENTE", exportJson);

        // 2. GDPR erasure must clear ComplianceFields
        var eraseResp = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new { confirm = true });
        eraseResp.EnsureSuccessStatusCode();

        var afterClient = await _client.GetFromJsonAsync<ClientFullDto>($"/api/clients/{clientId}", Json);
        Assert.NotNull(afterClient);
        Assert.True(afterClient!.ComplianceFields is null || afterClient.ComplianceFields.Count == 0);
    }
}
