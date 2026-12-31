using System.Diagnostics;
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

    private const string ChildProcessMarker = "HOTELDRUID_FATTURAPA_FRESH_PROCESS";

    private static async Task RunInFreshProcessAsync(string testName)
    {
        var assembly = typeof(BillingFatturaPaApiTests).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("vstest");
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add("--Tests:" + typeof(BillingFatturaPaApiTests).FullName + "." + testName);
        start.Environment[ChildProcessMarker] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdout + await stderr;
        Assert.True(process.ExitCode == 0, "Fresh-process run failed:" + Environment.NewLine + output);
        Assert.Contains("Passed!", output);
    }

    [Fact]
    public async Task Disabled_endpoints_return_404_and_the_add_on_assembly_is_not_loaded()
    {
        // Other tests in this process may already have enabled the add-on, so the AppDomain check
        // runs in a fresh test process that executes only this test.
        if (Environment.GetEnvironmentVariable(ChildProcessMarker) != "1")
        {
            await RunInFreshProcessAsync(nameof(Disabled_endpoints_return_404_and_the_add_on_assembly_is_not_loaded));
            return;
        }

        await StartAsync();
        await SaveConfigAsync(null);
        var doc = await SeedAndIssueInvoiceAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/billing/documents/{doc.Id}/einvoice/fatturapa")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync($"/api/billing/documents/{doc.Id}/einvoice/fatturapa/transmit", null)).StatusCode);
        Assert.False(BillingAddOnLoader.IsAssemblyLoaded(BillingAddOnLoader.FatturaPaAssembly),
            "The FatturaPA add-on assembly must not be loaded while the add-on is disabled.");

        // Switched off explicitly, even with a valid registration: still inactive and not loaded.
        await SaveConfigAsync(new FatturaPaSettingsDto(Enabled: false, PartitaIva: "01234567897", SdiRegistrationId: "SUBM70N"));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa")).StatusCode);
        Assert.False(BillingAddOnLoader.IsAssemblyLoaded(BillingAddOnLoader.FatturaPaAssembly));
    }

    [Theory]
    [InlineData("01234567898", "SUBM70N", "Partita IVA")]
    [InlineData(null, "SUBM70N", "Partita IVA")]
    [InlineData("01234567897", "BAD", "SDI")]
    [InlineData("01234567897", null, "SDI")]
    public async Task Enabling_without_a_valid_registration_is_refused_with_a_validation_error(string? piva, string? sdi, string expected)
    {
        await StartAsync();
        await SaveConfigAsync(null);
        var doc = await SeedAndIssueInvoiceAsync();

        var refused = await PutConfigAsync(new FatturaPaSettingsDto(Enabled: true, PartitaIva: piva, SdiRegistrationId: sdi));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.Content.ReadAsStringAsync();
        Assert.Contains("FatturaPA add-on cannot be enabled", body);
        Assert.Contains(expected, body);

        // Nothing was saved, so the add-on stays inactive and unloaded.
        var stored = await _client.GetFromJsonAsync<SystemConfiguration>("/api/system/configuration", Json);
        Assert.True(stored?.FatturaPa is null || !stored.FatturaPa.Enabled);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa")).StatusCode);
        Assert.False(BillingAddOnLoader.IsAssemblyLoaded(BillingAddOnLoader.FatturaPaAssembly));
    }

    [Fact]
    public async Task Enabled_with_valid_registration_downloads_xml_and_transmits_dry_run_only()
    {
        await StartAsync();
        await SaveConfigAsync(null);
        var doc = await SeedAndIssueInvoiceAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa")).StatusCode);

        // Enabling at runtime takes effect without a restart: the add-on loads on first use.
        await SaveConfigAsync(new FatturaPaSettingsDto(Enabled: true, PartitaIva: "01234567897", SdiRegistrationId: "SUBM70N", RegimeFiscale: "RF01", DryRunOnly: false));
        var okResp = await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa");
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        Assert.Contains("xml", okResp.Content.Headers.ContentType?.MediaType ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IT01234567897_", okResp.Content.Headers.ContentDisposition?.FileName ?? "");
        var xml = await okResp.Content.ReadAsStringAsync();
        Assert.Contains("FatturaElettronica", xml);
        Assert.Contains("<TipoDocumento>TD01</TipoDocumento>", xml);
        Assert.True(BillingAddOnLoader.IsAssemblyLoaded(BillingAddOnLoader.FatturaPaAssembly));

        var txResp = await _client.PostAsync($"/api/billing/documents/{doc.Id}/einvoice/fatturapa/transmit", null);
        Assert.Equal(HttpStatusCode.OK, txResp.StatusCode);
        var tx = await txResp.Content.ReadFromJsonAsync<EInvoiceTransmissionResult>(Json);
        Assert.NotNull(tx);
        Assert.False(tx!.Transmitted);
        Assert.True(tx.DryRun);

        // Switching it off again deactivates the endpoints.
        await SaveConfigAsync(null);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/billing/documents/{doc.Id}/fatturapa")).StatusCode);
    }

    private async Task StartAsync()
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
        await Task.CompletedTask;
    }

    private async Task<HttpResponseMessage> PutConfigAsync(FatturaPaSettingsDto? fatturaPa) =>
        await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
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

    private async Task SaveConfigAsync(FatturaPaSettingsDto? fatturaPa)
    {
        var save = await PutConfigAsync(fatturaPa);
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
