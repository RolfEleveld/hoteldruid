using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelGoogleMappingApiTests
{
    [Fact]
    public async Task Feature_off_refuses_google_mapping()
    {
        await using var host = await OpenHostAsync(channels: false);
        var read = await host.Client.GetAsync("/api/channels/google-mapping");
        Assert.Equal(HttpStatusCode.Conflict, read.StatusCode);
    }

    [Fact]
    public async Task Google_mapping_round_trips_room_types_and_offers()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room = await CreateRoomAsync(host.Client, "401", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 401", "Daily");
        await AssignAsync(host.Client, rack, room);
        var typeId = await CreateTypeAsync(host.Client, "Double 401", room);
        var offerId = await CreateOfferAsync(host.Client, "Rack 401", typeId, rack);

        var saved = await host.Client.PutAsJsonAsync("/api/channels/google-mapping", new
        {
            channelId = "google",
            googleHotelId = "g-hotel-1",
            partnerId = "partner-1",
            landingPageBaseUrl = "https://channels.example/book?token=hdweb_test",
            propertyName = "Villa Annunziata",
            address = "Via Roma 1",
            city = "Positano",
            countryCode = "IT",
            latitude = 40.628,
            longitude = 14.485,
            roomTypeMap = new Dictionary<string, string> { [typeId!] = "room-g1" },
            ratePlanMap = new Dictionary<string, string> { [offerId!] = "rate-g1" },
            enabled = false,
            dryRun = true
        });
        var body = await saved.Content.ReadAsStringAsync();
        Assert.True(saved.IsSuccessStatusCode, body);
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_google_mapping", "google.json")));

        var mapping = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/google-mapping");
        Assert.Equal("google", Text(mapping, "ChannelId"));
        Assert.Equal("g-hotel-1", Text(mapping, "GoogleHotelId"));
        Assert.Equal("room-g1", mapping.GetProperty(Name(mapping, "RoomTypeMap")).GetProperty(typeId!).GetString());
        Assert.Equal("rate-g1", mapping.GetProperty(Name(mapping, "RatePlanMap")).GetProperty(offerId!).GetString());
        Assert.Equal("Villa Annunziata", Text(mapping, "PropertyName"));
        Assert.Equal("Positano", Text(mapping, "City"));
        Assert.True(Flag(mapping, "DryRun"));
    }

    [Fact]
    public async Task Agent_can_store_google_delivery_state_for_the_desk()
    {
        await using var host = await OpenHostAsync(channels: true);
        var posted = new HttpRequestMessage(HttpMethod.Post, "/api/channels/google-status")
        {
            Content = JsonContent.Create(new
            {
                channelId = "google",
                lastError = "google-rejected",
                lastDryRun = true
            })
        };
        posted.Headers.TryAddWithoutValidation("X-HotelDruid-Channel-Agent", "local");
        var saved = await host.Client.SendAsync(posted);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var status = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/google-status");
        var delivery = status.GetProperty(Name(status, "Delivery"));
        Assert.Equal("google", Text(delivery, "ChannelId"));
        Assert.Equal("google-rejected", Text(delivery, "LastError"));
        Assert.True(Flag(delivery, "LastDryRun"));
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_google_state", "google.json")));
    }

    private static async Task<OpenHost> OpenHostAsync(bool channels)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-google-map-" + Guid.NewGuid().ToString("N"));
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
            var added = await host.Client.PostAsync("/api/channels/recipes/google", null);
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
