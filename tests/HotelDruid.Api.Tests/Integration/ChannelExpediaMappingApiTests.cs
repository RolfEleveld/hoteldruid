using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelExpediaMappingApiTests
{
    [Fact]
    public async Task Feature_off_refuses_expedia_mapping()
    {
        await using var host = await OpenHostAsync(channels: false);
        var read = await host.Client.GetAsync("/api/channels/expedia-mapping");
        Assert.Equal(HttpStatusCode.Conflict, read.StatusCode);
    }

    [Fact]
    public async Task Expedia_mapping_round_trips_room_types_and_offers()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room = await CreateRoomAsync(host.Client, "501", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 501", "Daily");
        await AssignAsync(host.Client, rack, room);
        var typeId = await CreateTypeAsync(host.Client, "Double 501", room);
        var offerId = await CreateOfferAsync(host.Client, "Rack 501", typeId, rack);

        var saved = await host.Client.PutAsJsonAsync("/api/channels/expedia-mapping", new
        {
            channelId = "expedia",
            propertyId = "exp-1",
            username = "desk-override",
            roomTypeMap = new Dictionary<string, string> { [typeId!] = "room-e1" },
            ratePlanMap = new Dictionary<string, string> { [offerId!] = "rate-e1" },
            enabled = false,
            dryRun = true
        });
        var body = await saved.Content.ReadAsStringAsync();
        Assert.True(saved.IsSuccessStatusCode, body);
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_expedia_mapping", "expedia.json")));
        Assert.DoesNotContain("expedia-secret", body);

        var mapping = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/expedia-mapping");
        Assert.Equal("expedia", Text(mapping, "ChannelId"));
        Assert.Equal("exp-1", Text(mapping, "PropertyId"));
        Assert.Equal("desk-override", Text(mapping, "Username"));
        Assert.Equal("room-e1", mapping.GetProperty(Name(mapping, "RoomTypeMap")).GetProperty(typeId!).GetString());
        Assert.Equal("rate-e1", mapping.GetProperty(Name(mapping, "RatePlanMap")).GetProperty(offerId!).GetString());
        Assert.True(Flag(mapping, "DryRun"));
    }

    [Fact]
    public async Task Agent_can_store_expedia_delivery_state_for_the_desk()
    {
        await using var host = await OpenHostAsync(channels: true);
        var posted = new HttpRequestMessage(HttpMethod.Post, "/api/channels/expedia-status")
        {
            Content = JsonContent.Create(new
            {
                channelId = "expedia",
                lastError = "expedia-rejected",
                lastDryRun = true,
                lastPollCount = 2
            })
        };
        posted.Headers.TryAddWithoutValidation("X-HotelDruid-Channel-Agent", "local");
        var saved = await host.Client.SendAsync(posted);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var status = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/expedia-status");
        var delivery = status.GetProperty(Name(status, "Delivery"));
        Assert.Equal("expedia", Text(delivery, "ChannelId"));
        Assert.Equal("expedia-rejected", Text(delivery, "LastError"));
        Assert.True(Flag(delivery, "LastDryRun"));
        Assert.Equal(2, delivery.GetProperty(Name(delivery, "LastPollCount")).GetInt32());
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_expedia_state", "expedia.json")));
    }

    private static async Task<OpenHost> OpenHostAsync(bool channels)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-expedia-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var host = new OpenHost(factory, root);
        SystemConfiguration? existing = null;
        var current = await host.Client.GetAsync("/api/system/configuration");
        if (current.IsSuccessStatusCode)
            existing = await current.Content.ReadFromJsonAsync<SystemConfiguration>();
        existing ??= new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 };
        existing.ChannelManagementAllowed = channels;
        var saved = await host.Client.PutAsJsonAsync("/api/system/configuration", existing);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        if (channels)
        {
            var added = await host.Client.PostAsync("/api/channels/recipes/expedia", null);
            Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync());
        }
        return host;
    }

    private static async Task<string> CreateRoomAsync(HttpClient client, string name, int capacity)
    {
        var response = await client.PostAsJsonAsync("/api/rooms", new { name, capacity });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task<string> CreateTariffAsync(HttpClient client, string name, string rateUnit)
    {
        var response = await client.PostAsJsonAsync("/api/tariffs", new
        {
            name,
            applicabilityMode = "AnyDay",
            pricePerNight = 80,
            priority = 1,
            isActive = true,
            targetType = "Room",
            rateUnit
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task AssignAsync(HttpClient client, string tariffId, string roomId)
    {
        var response = await client.PostAsJsonAsync("/api/tariff-assignments", new { tariffId, targetType = "Room", targetId = roomId });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> CreateTypeAsync(HttpClient client, string name, string roomId)
    {
        var response = await client.PostAsJsonAsync("/api/channels/room-types", new { name, roomIds = new[] { roomId }, enabled = true });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task<string> CreateOfferAsync(HttpClient client, string name, string roomTypeId, string tariffId)
    {
        var response = await client.PostAsJsonAsync("/api/channels/offers", new { name, roomTypeId, tariffId, enabled = true });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static string Name(JsonElement element, string pascal)
        => element.TryGetProperty(pascal, out _) ? pascal : char.ToLowerInvariant(pascal[0]) + pascal[1..];

    private static string? Text(JsonElement element, string pascal)
    {
        var name = Name(element, pascal);
        return element.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private static bool Flag(JsonElement element, string pascal)
    {
        var name = Name(element, pascal);
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private sealed class OpenHost(WebApplicationFactory<Program> factory, string root) : IAsyncDisposable
    {
        public HttpClient Client { get; } = factory.CreateClient();
        public string Root { get; } = root;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await factory.DisposeAsync();
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }
}
