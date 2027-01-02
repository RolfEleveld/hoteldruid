using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class SwitzerlandComplianceApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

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
        if (_factory is not null) await _factory.DisposeAsync();
        if (_root is not null && Directory.Exists(_root))
        {
            try { Directory.Delete(_root, true); } catch { }
        }
    }

    private async Task StartAsync(DateTime startUtc)
    {
        _root = Path.Combine(Path.GetTempPath(), $"hd-ch-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _clock = new MutableBillingClock(startUtc);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DataRoot", _root);
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(_clock);
            });
        });
        _client = _factory.CreateClient();
        await _client.GetAsync("/api/health");
    }

    [Fact]
    public async Task Switzerland_pack_is_unloaded_when_disabled_and_generates_all_obligations_and_seeded_rates_when_enabled()
    {
        await StartAsync(new DateTime(2027, 4, 15, 10, 0, 0, DateTimeKind.Utc));

        // 1. Verify CH pack is inactive by default
        var disabledStatus = await _client.GetFromJsonAsync<CompliancePackStatusDto>("/api/compliance/CH", Json);
        Assert.NotNull(disabledStatus);
        Assert.False(disabledStatus.PackEnabled);
        Assert.False(disabledStatus.AssemblyLoaded);

        // 2. Verify CH seed rates (Zurich, Geneva, Lucerne, dated Swiss VAT) are auto-seeded with status="verify"
        var rates = await _client.GetFromJsonAsync<List<ComplianceTaxRateTable>>("/api/compliance/CH/rates", Json);
        Assert.NotNull(rates);
        Assert.Contains(rates, r => r.MunicipalityKey == "zurich-citytax" && r.Status == "verify");
        Assert.Contains(rates, r => r.MunicipalityKey == "geneva-taxe-sejour" && r.Status == "verify");
        Assert.Contains(rates, r => r.MunicipalityKey == "lucerne-kurtaxe" && r.Status == "verify");
        Assert.Contains(rates, r => r.MunicipalityKey == "vat-ch" && r.Status == "verify" && r.Periods.Count == 2);

        // 3. Enable CH compliance pack
        var config = new SystemConfiguration
        {
            DefaultCurrency = "CHF",
            DefaultYear = 2027,
            CountryCode = "CH",
            Compliance = new CountryComplianceSettingsDto()
        };
        config.Compliance.Switzerland = new SwitzerlandComplianceSettings
        {
            Enabled = true,
            Meldeschein = new SwitzerlandMeldescheinSettings
            {
                Enabled = true,
                CantonalChannel = "zh-kapo",
                CantonCode = "ZH",
                EstablishmentCode = "ZH-API-01",
                AccommodationName = "Hotel Zürich Test"
            },
            Hesta = new SwitzerlandHestaSettings
            {
                Enabled = true,
                BurNumber = "99887766",
                EstablishmentName = "Hotel Zürich Test",
                CantonCode = "ZH",
                AvailableRooms = 20,
                AvailableBeds = 40
            },
            QrBill = new SwitzerlandQrBillSettings
            {
                Enabled = true,
                QrIban = "CH4431999123000889012",
                CreditorName = "Hotel Zürich Test AG",
                CreditorStreet = "Bahnhofstrasse",
                CreditorBuildingNumber = "1",
                CreditorPostalCode = "8001",
                CreditorTown = "Zürich",
                CreditorCountry = "CH",
                Currency = "CHF"
            },
            Kurtaxe = new SwitzerlandKurtaxeSettings
            {
                Enabled = true,
                MunicipalityProfile = "zurich-citytax",
                MunicipalityName = "Zürich",
                CantonCode = "ZH",
                EstablishmentCategory = "hotel",
                Currency = "CHF"
            }
        };

        var putRes = await _client.PutAsJsonAsync("/api/system/configuration", config);
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);

        var status = await _client.GetFromJsonAsync<CompliancePackStatusDto>("/api/compliance/CH", Json);
        Assert.NotNull(status);
        Assert.True(status.PackEnabled);
        Assert.True(status.AssemblyLoaded);
        Assert.Equal(4, status.Obligations.Count);

        // Generate HESTA, QR-bill, and Kurtaxe
        foreach (var ob in new[] { "hesta-ch", "qrbill-ch", "kurtaxe-ch" })
        {
            var gen = await _client.PostAsJsonAsync($"/api/compliance/CH/obligations/{ob}/generate",
                new CompliancePeriodRequest(new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30)));
            Assert.Equal(HttpStatusCode.OK, gen.StatusCode);
        }

        var docs = await _client.GetFromJsonAsync<List<ComplianceDocumentRecord>>("/api/compliance/CH/documents", Json);
        Assert.NotNull(docs);
        Assert.True(docs.Count >= 3);
    }
}
