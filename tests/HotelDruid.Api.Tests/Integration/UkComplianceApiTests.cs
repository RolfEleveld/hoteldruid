using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared.Compliance;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class UkComplianceApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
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

    [Fact]
    public async Task Uk_pack_stays_inactive_until_enabled_and_serves_dated_seed_rates()
    {
        _root = Path.Combine(Path.GetTempPath(), $"hd-gb-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("FileStorage:DataRoot", _root);
            b.UseSetting("Authentication:Mode", "Disabled");
        });
        _client = _factory.CreateClient();

        var packs = await _client.GetFromJsonAsync<List<CompliancePackSummaryDto>>("/api/compliance/packs", Json);
        Assert.NotNull(packs);
        var gb = Assert.Single(packs!, p => p.CountryCode == "GB");
        Assert.False(gb.PackEnabled);
        Assert.Equal(4, gb.TotalObligationCount);

        var resp = await _client.PostAsJsonAsync("/api/compliance/GB/obligations/mtd-vat-gb/validate", new { });
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);

        var rates = await _client.GetFromJsonAsync<List<ComplianceTaxRateTable>>("/api/compliance/GB/rates", Json);
        Assert.NotNull(rates);
        Assert.Contains(rates!, r => r.MunicipalityKey == "gb-vat" && r.Status == "verify");
        Assert.Contains(rates!, r => r.MunicipalityKey == "edinburgh-visitor-levy" && r.Status == "verify");
        Assert.Contains(rates!, r => r.MunicipalityKey == "wales-visitor-levy" && r.Status == "verify");
    }
}
