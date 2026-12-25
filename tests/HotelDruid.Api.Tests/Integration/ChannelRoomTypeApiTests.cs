using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelRoomTypeApiTests
{
    [Fact]
    public async Task Feature_off_refuses_room_type_and_offer_reads()
    {
        await using var host = await OpenHostAsync(channels: false);
        var types = await host.Client.GetAsync("/api/channels/room-types");
        Assert.Equal(HttpStatusCode.Conflict, types.StatusCode);
        var offers = await host.Client.GetAsync("/api/channels/offers");
        Assert.Equal(HttpStatusCode.Conflict, offers.StatusCode);
        var plans = await host.Client.GetAsync("/api/channels/rate-plans");
        Assert.Equal(HttpStatusCode.Conflict, plans.StatusCode);
    }

    [Fact]
    public async Task Room_type_and_daily_offer_round_trip()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room1 = await CreateRoomAsync(host.Client, "201", 2);
        var room2 = await CreateRoomAsync(host.Client, "202", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack", "Daily");
        await AssignAsync(host.Client, rack, room1);
        await AssignAsync(host.Client, rack, room2);

        var savedType = await host.Client.PostAsJsonAsync("/api/channels/room-types", new
        {
            name = "Double",
            roomIds = new[] { room1, room2 },
            enabled = true
        });
        var typeBody = await savedType.Content.ReadAsStringAsync();
        Assert.True(savedType.IsSuccessStatusCode, typeBody);
        using var typeDoc = JsonDocument.Parse(typeBody);
        var typeId = Text(typeDoc.RootElement, "Id");
        Assert.False(string.IsNullOrWhiteSpace(typeId));
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_room_types", typeId + ".json")));

        var savedOffer = await host.Client.PostAsJsonAsync("/api/channels/offers", new
        {
            name = "Rack double",
            roomTypeId = typeId,
            tariffId = rack,
            enabled = true
        });
        var offerBody = await savedOffer.Content.ReadAsStringAsync();
        Assert.True(savedOffer.IsSuccessStatusCode, offerBody);
        using var offerDoc = JsonDocument.Parse(offerBody);
        var offerId = Text(offerDoc.RootElement, "Id");
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_offers", offerId + ".json")));

        var types = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/room-types");
        Assert.Equal(1, types.GetArrayLength());
        var offers = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/offers");
        Assert.Equal(1, offers.GetArrayLength());
        Assert.Equal("Rack double", Text(offers[0], "Name"));

        var plans = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/rate-plans");
        Assert.True(plans.GetArrayLength() >= 2);
        Assert.Contains(plans.EnumerateArray(), row => Text(row, "RoomId") == room1);

        var work = await host.Client.SendAsync(AgentWork());
        var workBody = await work.Content.ReadAsStringAsync();
        Assert.True(work.IsSuccessStatusCode, workBody);
        using var workDoc = JsonDocument.Parse(workBody);
        Assert.Equal(1, workDoc.RootElement.GetProperty(Name(workDoc.RootElement, "RoomTypes")).GetArrayLength());
        Assert.Equal(1, workDoc.RootElement.GetProperty(Name(workDoc.RootElement, "Offers")).GetArrayLength());
    }

    [Fact]
    public async Task Weekly_tariff_cannot_become_an_offer()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room = await CreateRoomAsync(host.Client, "301", 2);
        var week = await CreateTariffAsync(host.Client, "Week", "Weekly");
        await AssignAsync(host.Client, week, room);
        var savedType = await host.Client.PostAsJsonAsync("/api/channels/room-types", new
        {
            name = "Weekly double",
            roomIds = new[] { room },
            enabled = true
        });
        using var typeDoc = JsonDocument.Parse(await savedType.Content.ReadAsStringAsync());
        var typeId = Text(typeDoc.RootElement, "Id");

        var offer = await host.Client.PostAsJsonAsync("/api/channels/offers", new
        {
            name = "Week offer",
            roomTypeId = typeId,
            tariffId = week,
            enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, offer.StatusCode);
        var body = await offer.Content.ReadAsStringAsync();
        Assert.Contains("tariff-daily-only", body);
    }

    [Fact]
    public async Task Room_cannot_belong_to_two_types_and_type_in_use_cannot_be_deleted()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room = await CreateRoomAsync(host.Client, "401", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 401", "Daily");
        await AssignAsync(host.Client, rack, room);

        var first = await host.Client.PostAsJsonAsync("/api/channels/room-types", new
        {
            name = "First",
            roomIds = new[] { room },
            enabled = true
        });
        using var firstDoc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var firstId = Text(firstDoc.RootElement, "Id");

        var second = await host.Client.PostAsJsonAsync("/api/channels/room-types", new
        {
            name = "Second",
            roomIds = new[] { room },
            enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);

        var offer = await host.Client.PostAsJsonAsync("/api/channels/offers", new
        {
            name = "Offer 401",
            roomTypeId = firstId,
            tariffId = rack,
            enabled = true
        });
        Assert.True(offer.IsSuccessStatusCode, await offer.Content.ReadAsStringAsync());

        var deleted = await host.Client.DeleteAsync($"/api/channels/room-types/{firstId}");
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
    }

    [Fact]
    public async Task Tariff_must_be_assigned_to_every_room_of_the_type()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room1 = await CreateRoomAsync(host.Client, "501", 2);
        var room2 = await CreateRoomAsync(host.Client, "502", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 501", "Daily");
        await AssignAsync(host.Client, rack, room1);

        var savedType = await host.Client.PostAsJsonAsync("/api/channels/room-types", new
        {
            name = "Pair",
            roomIds = new[] { room1, room2 },
            enabled = true
        });
        using var typeDoc = JsonDocument.Parse(await savedType.Content.ReadAsStringAsync());
        var typeId = Text(typeDoc.RootElement, "Id");

        var offer = await host.Client.PostAsJsonAsync("/api/channels/offers", new
        {
            name = "Partial",
            roomTypeId = typeId,
            tariffId = rack,
            enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, offer.StatusCode);
        Assert.Contains("tariff-not-on-rooms", await offer.Content.ReadAsStringAsync());
    }

    private static HttpRequestMessage AgentWork()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/channels/agent/work");
        request.Headers.TryAddWithoutValidation("X-HotelDruid-Channel-Agent", "local");
        return request;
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

    private static async Task<OpenChannelHost> OpenHostAsync(bool channels)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-channel-types-" + Guid.NewGuid().ToString("N"));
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
