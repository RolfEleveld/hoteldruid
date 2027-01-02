using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class AustriaComplianceApiTests : IAsyncLifetime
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
    public async Task Austria_pack_stays_inactive_until_enabled_and_serves_dated_seed_rates()
    {
        _root = Path.Combine(Path.GetTempPath(), $"hd-at-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("FileStorage:DataRoot", _root);
            b.UseSetting("Authentication:Mode", "Disabled");
        });
        _client = _factory.CreateClient();

        var packs = await _client.GetFromJsonAsync<List<CompliancePackSummaryDto>>("/api/compliance/packs", Json);
        Assert.NotNull(packs);
        var at = Assert.Single(packs!, p => p.CountryCode == "AT");
        Assert.False(at.PackEnabled);
        Assert.Equal(5, at.TotalObligationCount);

        var resp = await _client.PostAsJsonAsync("/api/compliance/AT/obligations/rksv-at/validate", new { });
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);

        var rates = await _client.GetFromJsonAsync<List<ComplianceTaxRateTable>>("/api/compliance/AT/rates", Json);
        Assert.NotNull(rates);
        Assert.Contains(rates!, r => r.MunicipalityKey == "vienna" && r.Status == "verify");
        Assert.Contains(rates!, r => r.MunicipalityKey == "at-vat" && r.Status == "verify");
    }
}
