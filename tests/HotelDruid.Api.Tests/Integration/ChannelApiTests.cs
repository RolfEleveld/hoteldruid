using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Channels;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelApiTests
{
    [Fact]
    public async Task Feature_off_reports_status_and_refuses_channel_writes()
    {
        await using var host = await OpenHostAsync(channels: false, pats: false);
        var status = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/status");
        Assert.False(Flag(status, "Allowed"));

        var queued = await host.Client.PostAsJsonAsync("/api/channels/stand-in/requests", new
        {
            lastName = "Rossi",
            arrival = "2027-06-01",
            departure = "2027-06-03"
        });
        Assert.Equal(HttpStatusCode.Conflict, queued.StatusCode);
    }

    [Fact]
    public async Task Enabling_the_feature_creates_the_key_and_the_stand_in_channel()
    {
        await using var host = await OpenHostAsync(channels: true, pats: false);
        var status = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/status");
        Assert.True(Flag(status, "Allowed"));
        Assert.False(string.IsNullOrWhiteSpace(Text(status, "PublicKeyPem")));
        Assert.Contains(status.GetProperty(Name(status, "Channels")).EnumerateArray(), row => Text(row, "Id") == "stand-in");

        var keyFile = Path.Combine(host.Root, "collections", "channel_keys", "hotel.json");
        Assert.True(File.Exists(keyFile));
        var keyJson = await File.ReadAllTextAsync(keyFile);
        Assert.Contains("PrivateKeyPem", keyJson, StringComparison.OrdinalIgnoreCase);

        var publicKey = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/public-key");
        Assert.DoesNotContain("PRIVATE", Text(publicKey, "PublicKeyPem"));
    }

    [Fact]
    public async Task Service_account_tick_delivers_a_stand_in_request()
    {
        await using var host = await OpenHostAsync(channels: true, pats: false);
        var queued = await host.Client.PostAsJsonAsync("/api/channels/stand-in/requests", new
        {
            lastName = "Bianchi",
            arrival = "2027-07-10",
            departure = "2027-07-12",
            bookingReference = "SI-100"
        });
        Assert.True(queued.IsSuccessStatusCode, await queued.Content.ReadAsStringAsync());

        using var tick = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
        tick.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
        var response = await host.Client.SendAsync(tick);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.True(Flag(doc.RootElement, "Ok"));
        Assert.Equal(1, Number(doc.RootElement, "Deliveries"));

        var deliveries = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/deliveries");
        Assert.Equal(1, deliveries.GetArrayLength());
        Assert.Equal("SI-100", Text(deliveries[0], "BookingReference"));
        Assert.Equal("conflict", Text(deliveries[0], "Status"));
        Assert.False(string.IsNullOrWhiteSpace(Text(deliveries[0], "BookingId")));
    }

    [Fact]
    public async Task Agent_tick_without_the_header_is_refused()
    {
        await using var host = await OpenHostAsync(channels: true, pats: false);
        var response = await host.Client.PostAsync("/api/channels/agent/tick", null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Feature_off_tick_returns_feature_off()
    {
        await using var host = await OpenHostAsync(channels: false, pats: false);
        using var tick = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
        tick.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
        var response = await host.Client.SendAsync(tick);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.False(Flag(doc.RootElement, "Ok"));
        Assert.Equal("feature-off", Text(doc.RootElement, "Error"));
    }

    [Fact]
    public async Task Pat_mode_accepts_basic_pat_and_refuses_service_account_tick()
    {
        await using var host = await OpenHostAsync(channels: true, pats: true);
        var settings = await host.Client.PutAsJsonAsync("/api/channels/settings", new
        {
            authMode = "pat",
            hotelUrl = "http://127.0.0.1:5001"
        });
        Assert.True(settings.IsSuccessStatusCode, await settings.Content.ReadAsStringAsync());

        using var serviceTick = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
        serviceTick.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
        var refused = await host.Client.SendAsync(serviceTick);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var token = await CreatePatAsync(host.Client, "channels:write");
        var agent = host.Anonymous();
        agent.DefaultRequestHeaders.Authorization = Basic(token);
        using var patTick = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
        patTick.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
        var accepted = await agent.SendAsync(patTick);
        var body = await accepted.Content.ReadAsStringAsync();
        Assert.True(accepted.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.True(Flag(doc.RootElement, "Ok"));
    }

    [Fact]
    public async Task Read_scope_cannot_tick_and_rooms_scope_cannot_read_channels()
    {
        await using var host = await OpenHostAsync(channels: true, pats: true);
        var read = await CreatePatAsync(host.Client, "channels:read");
        var rooms = await CreatePatAsync(host.Client, "rooms:read");

        var reader = host.Anonymous();
        reader.DefaultRequestHeaders.Authorization = Basic(read);
        var status = await reader.GetAsync("/api/channels/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var tick = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
        tick.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
        var denied = await reader.SendAsync(tick);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var outsider = host.Anonymous();
        outsider.DefaultRequestHeaders.Authorization = Basic(rooms);
        var blocked = await outsider.GetAsync("/api/channels/status");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
    }

    [Fact]
    public async Task Pat_mode_cannot_be_saved_when_pats_are_off()
    {
        await using var host = await OpenHostAsync(channels: true, pats: false);
        var saved = await host.Client.PutAsJsonAsync("/api/channels/settings", new { authMode = "pat" });
        Assert.Equal(HttpStatusCode.Conflict, saved.StatusCode);
    }

    private static async Task<OpenChannelHost> OpenHostAsync(bool channels, bool pats)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-channels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var host = new OpenChannelHost(factory, root);
        await SaveConfigAsync(host.Client, channels, pats);
        return host;
    }

    private static async Task SaveConfigAsync(HttpClient client, bool channels, bool pats)
    {
        SystemConfiguration? existing = null;
        var current = await client.GetAsync("/api/system/configuration");
        if (current.IsSuccessStatusCode)
            existing = await current.Content.ReadFromJsonAsync<SystemConfiguration>();
        existing ??= new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 };
        existing.ChannelManagementAllowed = channels;
        existing.PersonalAccessTokensAllowed = pats;
        var saved = await client.PutAsJsonAsync("/api/system/configuration", existing);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    private static async Task<string> CreatePatAsync(HttpClient client, string scope)
    {
        var response = await client.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "channel-agent",
            scopes = new[] { scope },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30)
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("Token", out var pascal) || doc.RootElement.TryGetProperty("token", out pascal))
            return pascal.GetString()!;
        throw new InvalidOperationException("The create response did not include the token: " + body);
    }

    private static AuthenticationHeaderValue Basic(string pat)
        => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));

    private static string Name(JsonElement element, string pascal)
        => element.TryGetProperty(pascal, out _) ? pascal : char.ToLowerInvariant(pascal[0]) + pascal[1..];

    private static bool Flag(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetBoolean();

    private static int Number(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetInt32();

    private static string? Text(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetString();

    private sealed class OpenChannelHost(WebApplicationFactory<Program> factory, string root) : IAsyncDisposable
    {
        public string Root { get; } = root;
        public HttpClient Client { get; } = factory.CreateClient();
        public HttpClient Anonymous() => factory.CreateClient();

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            factory.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }
}
