using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelBookingMappingApiTests
{
    [Fact]
    public async Task Feature_off_refuses_booking_mapping()
    {
        await using var host = await OpenHostAsync(channels: false);
        var read = await host.Client.GetAsync("/api/channels/booking-mapping");
        Assert.Equal(HttpStatusCode.Conflict, read.StatusCode);
    }

    [Fact]
    public async Task Booking_mapping_round_trips_room_types_and_offers()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room = await CreateRoomAsync(host.Client, "301", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 301", "Daily");
        await AssignAsync(host.Client, rack, room);
        var typeId = await CreateTypeAsync(host.Client, "Double 301", room);
        var offerId = await CreateOfferAsync(host.Client, "Rack 301", typeId, rack);

        var saved = await host.Client.PutAsJsonAsync("/api/channels/booking-mapping", new
        {
            channelId = "stand-in",
            bookingHotelId = "bdc-hotel-1",
            currencyCode = "EUR",
            roomTypeMap = new Dictionary<string, string> { [typeId!] = "room-101" },
            ratePlanMap = new Dictionary<string, string> { [offerId!] = "rate-202" },
            enabled = false,
            dryRun = true
        });
        var body = await saved.Content.ReadAsStringAsync();
        Assert.True(saved.IsSuccessStatusCode, body);
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_booking_mapping", "booking.json")));

        var mapping = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/booking-mapping");
        Assert.Equal("stand-in", Text(mapping, "ChannelId"));
        Assert.Equal("bdc-hotel-1", Text(mapping, "BookingHotelId"));
        Assert.Equal("room-101", mapping.GetProperty(Name(mapping, "RoomTypeMap")).GetProperty(typeId!).GetString());
        Assert.Equal("rate-202", mapping.GetProperty(Name(mapping, "RatePlanMap")).GetProperty(offerId!).GetString());
        Assert.True(Flag(mapping, "DryRun"));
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
        var response = await client.PostAsJsonAsync("/api/tariff-assignments", new
        {
            tariffId,
            targetType = "Room",
            targetId = roomId
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> CreateTypeAsync(HttpClient client, string name, params string[] roomIds)
    {
        var response = await client.PostAsJsonAsync("/api/channels/room-types", new { name, roomIds, enabled = true });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task<string> CreateOfferAsync(HttpClient client, string name, string roomTypeId, string tariffId)
    {
        var response = await client.PostAsJsonAsync("/api/channels/offers", new
        {
            name,
            roomTypeId,
            tariffId,
            enabled = true
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task<OpenChannelHost> OpenHostAsync(bool channels)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-channel-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var host = new OpenChannelHost(factory, root);
        await SaveConfigAsync(host.Client, channels);
        return host;
    }

    private static async Task SaveConfigAsync(HttpClient client, bool channels)
    {
        SystemConfiguration? existing = null;
        var current = await client.GetAsync("/api/system/configuration");
        if (current.IsSuccessStatusCode)
            existing = await current.Content.ReadFromJsonAsync<SystemConfiguration>();
        existing ??= new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 };
        existing.ChannelManagementAllowed = channels;
        var saved = await client.PutAsJsonAsync("/api/system/configuration", existing);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    private static string Name(JsonElement element, string pascal)
        => element.TryGetProperty(pascal, out _) ? pascal : char.ToLowerInvariant(pascal[0]) + pascal[1..];

    private static bool Flag(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetBoolean();

    private static string? Text(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetString();

    private sealed class OpenChannelHost(WebApplicationFactory<Program> factory, string root) : IAsyncDisposable
    {
        public string Root { get; } = root;
        public HttpClient Client { get; } = factory.CreateClient();

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            factory.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }
}
