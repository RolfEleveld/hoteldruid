using System.Net;
using System.Net.Http.Json;
using HotelDruid.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class StandbyApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;

    public Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), $"api-standby-tests-{Guid.NewGuid()}");
        Directory.CreateDirectory(_testDataRoot);
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("DataRoot", _testDataRoot);
                builder.UseSetting("Standby", "true");
            });
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_testDataRoot))
        {
            try { Directory.Delete(_testDataRoot, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Standby_answers_health_and_status()
    {
        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var status = await _client.GetFromJsonAsync<StatusDto>("/api/status");
        Assert.NotNull(status);
        Assert.True(status!.Standby);
    }

    [Fact]
    public async Task Standby_rejects_writes()
    {
        var response = await _client.PutAsJsonAsync("/api/system/configuration", new { Id = "system", DefaultCurrency = "EUR" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("X-Forwarded-For", "203.0.113.9")]
    [InlineData("Forwarded", "for=203.0.113.9")]
    [InlineData("X-Real-IP", "203.0.113.9")]
    public async Task Activate_refuses_a_proxied_local_request(string header, string value)
    {
        using var activate = new HttpRequestMessage(HttpMethod.Post, "/api/system/activate");
        activate.Headers.TryAddWithoutValidation(header, value);
        var activateResponse = await _client.SendAsync(activate);
        Assert.Equal(HttpStatusCode.Forbidden, activateResponse.StatusCode);

        var status = await _client.GetFromJsonAsync<StatusDto>("/api/status");
        Assert.NotNull(status);
        Assert.True(status!.Standby);
    }

    [Theory]
    [InlineData("X-Forwarded-For", "203.0.113.9")]
    [InlineData("Forwarded", "for=203.0.113.9")]
    [InlineData("X-Real-IP", "203.0.113.9")]
    public async Task Trigger_refuses_a_proxied_local_request(string header, string value)
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"api-trigger-tests-{Guid.NewGuid()}");
        Directory.CreateDirectory(dataRoot);
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("DataRoot", dataRoot));
        using var client = factory.CreateClient();
        try
        {
            using var trigger = new HttpRequestMessage(HttpMethod.Post, "/api/system/update/trigger");
            trigger.Headers.TryAddWithoutValidation(header, value);
            var triggerResponse = await client.SendAsync(trigger);
            Assert.Equal(HttpStatusCode.Forbidden, triggerResponse.StatusCode);
        }
        finally
        {
            try { Directory.Delete(dataRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Activate_leaves_standby_without_a_restart()
    {
        var activate = await _client.PostAsync("/api/system/activate", null);
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var status = await _client.GetFromJsonAsync<StatusDto>("/api/status");
        Assert.NotNull(status);
        Assert.False(status!.Standby);

        var write = await _client.PutAsJsonAsync("/api/system/configuration", new
        {
            Id = "system",
            DefaultCurrency = "EUR",
            DefaultYear = DateTime.UtcNow.Year
        });
        Assert.True(write.IsSuccessStatusCode || write.StatusCode == HttpStatusCode.BadRequest);
    }

    private sealed class StatusDto
    {
        public bool Standby { get; set; }
        public string? BuildNumber { get; set; }
    }
}
