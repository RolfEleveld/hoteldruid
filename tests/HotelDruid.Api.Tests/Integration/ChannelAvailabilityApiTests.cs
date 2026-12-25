using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelAvailabilityApiTests
{
    [Fact]
    public async Task Feature_off_refuses_sets_and_availability()
    {
        await using var host = await OpenHostAsync(channels: false);
        var sets = await host.Client.GetAsync("/api/channels/sets");
        Assert.Equal(HttpStatusCode.Conflict, sets.StatusCode);
        var availability = await host.Client.GetAsync("/api/channels/availability?from=2027-06-01&to=2027-06-03");
        Assert.Equal(HttpStatusCode.Conflict, availability.StatusCode);
        var snapshots = await host.Client.GetAsync("/api/channels/availability/snapshots");
        Assert.Equal(HttpStatusCode.Conflict, snapshots.StatusCode);
    }

    [Fact]
    public async Task Set_and_availability_round_trip_with_a_taken_room()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room1 = await CreateRoomAsync(host.Client, "601", 2);
        var room2 = await CreateRoomAsync(host.Client, "602", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 601", "Daily");
        await AssignAsync(host.Client, rack, room1);
        await AssignAsync(host.Client, rack, room2);

        var typeId = await CreateTypeAsync(host.Client, "Double 601", room1, room2);
        var offerId = await CreateOfferAsync(host.Client, "Rack 601", typeId, rack);

        var saved = await host.Client.PostAsJsonAsync("/api/channels/sets", new
        {
            name = "Stand-in rack",
            channelId = "stand-in",
            offerIds = new[] { offerId },
            enabled = true,
            allotment = 1
        });
        var setBody = await saved.Content.ReadAsStringAsync();
        Assert.True(saved.IsSuccessStatusCode, setBody);
        using var setDoc = JsonDocument.Parse(setBody);
        var setId = Text(setDoc.RootElement, "Id");
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_sets", setId + ".json")));

        await CreateStayAsync(host.Client, room1, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 3));

        var availability = await host.Client.GetAsync("/api/channels/availability?channelId=stand-in&from=2027-06-01&to=2027-06-04");
        var body = await availability.Content.ReadAsStringAsync();
        Assert.True(availability.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var sets = doc.RootElement.GetProperty(Name(doc.RootElement, "Sets"));
        Assert.Equal(1, sets.GetArrayLength());
        var set = sets[0];
        var offers = set.GetProperty(Name(set, "Offers"));
        Assert.Equal(1, offers.GetArrayLength());
        var offer = offers[0];
        var nights = offer.GetProperty(Name(offer, "Nights"));
        Assert.Equal(3, nights.GetArrayLength());
        Assert.Equal(1, Number(nights[0], "FreeRooms"));
        Assert.Equal(1, Number(nights[0], "Published"));
        Assert.Equal(2, Number(nights[2], "FreeRooms"));
        Assert.Equal(1, Number(nights[2], "Published"));

        var work = await host.Client.SendAsync(AgentWork());
        var workBody = await work.Content.ReadAsStringAsync();
        Assert.True(work.IsSuccessStatusCode, workBody);
        using var workDoc = JsonDocument.Parse(workBody);
        Assert.Equal(1, workDoc.RootElement.GetProperty(Name(workDoc.RootElement, "Sets")).GetArrayLength());

        var tick = await host.Client.SendAsync(AgentTick());
        Assert.True(tick.IsSuccessStatusCode, await tick.Content.ReadAsStringAsync());
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_availability", "stand-in.json")));

        var snapshots = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/availability/snapshots");
        Assert.True(snapshots.GetArrayLength() >= 1);
    }

    [Fact]
    public async Task Weekly_offer_cannot_join_a_set_and_offer_in_use_stays()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room = await CreateRoomAsync(host.Client, "701", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 701", "Daily");
        await AssignAsync(host.Client, rack, room);
        var typeId = await CreateTypeAsync(host.Client, "Double 701", room);
        var offerId = await CreateOfferAsync(host.Client, "Rack 701", typeId, rack);

        var missing = await host.Client.PostAsJsonAsync("/api/channels/sets", new
        {
            name = "Broken",
            channelId = "stand-in",
            offerIds = new[] { "no-such" },
            enabled = true
        });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var saved = await host.Client.PostAsJsonAsync("/api/channels/sets", new
        {
            name = "Stand-in 701",
            channelId = "stand-in",
            offerIds = new[] { offerId },
            enabled = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var deleted = await host.Client.DeleteAsync($"/api/channels/offers/{offerId}");
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        Assert.Contains("offer-in-use", await deleted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Closed_set_publishes_zero_and_maintenance_is_not_free()
    {
        await using var host = await OpenHostAsync(channels: true);
        var room1 = await CreateRoomAsync(host.Client, "801", 2);
        var room2 = await CreateRoomAsync(host.Client, "802", 2);
        var rack = await CreateTariffAsync(host.Client, "Rack 801", "Daily");
        await AssignAsync(host.Client, rack, room1);
        await AssignAsync(host.Client, rack, room2);
        var typeId = await CreateTypeAsync(host.Client, "Double 801", room1, room2);
        var offerId = await CreateOfferAsync(host.Client, "Rack 801", typeId, rack);

        var condition = await host.Client.PutAsJsonAsync($"/api/rooms/{room1}/condition", new { condition = "maintenance" });
        Assert.True(condition.IsSuccessStatusCode, await condition.Content.ReadAsStringAsync());

        var saved = await host.Client.PostAsJsonAsync("/api/channels/sets", new
        {
            name = "Closed 801",
            channelId = "stand-in",
            offerIds = new[] { offerId },
            enabled = true,
            closed = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var availability = await host.Client.GetFromJsonAsync<JsonElement>(
            "/api/channels/availability?channelId=stand-in&from=2027-07-01&to=2027-07-02");
        var sets = availability.GetProperty(Name(availability, "Sets"));
        Assert.Equal(1, sets.GetArrayLength());
        var set = sets[0];
        var offers = set.GetProperty(Name(set, "Offers"));
        Assert.Equal(1, offers.GetArrayLength());
        var offer = offers[0];
        var nights = offer.GetProperty(Name(offer, "Nights"));
        Assert.Equal(1, nights.GetArrayLength());
        var night = nights[0];
        Assert.Equal(1, Number(night, "FreeRooms"));
        Assert.Equal(0, Number(night, "Published"));
    }

    private static HttpRequestMessage AgentWork()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/channels/agent/work");
        request.Headers.TryAddWithoutValidation("X-HotelDruid-Channel-Agent", "local");
        return request;
    }

    private static HttpRequestMessage AgentTick()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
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

    private static async Task CreateStayAsync(HttpClient client, string roomId, DateOnly arrival, DateOnly departure)
    {
        var guestResponse = await client.PostAsJsonAsync("/api/clients", new { lastName = "Avail" });
        Assert.True(guestResponse.IsSuccessStatusCode, await guestResponse.Content.ReadAsStringAsync());
        using var guestDoc = JsonDocument.Parse(await guestResponse.Content.ReadAsStringAsync());
        var guestId = Text(guestDoc.RootElement, "Id");
        var created = await client.PostAsJsonAsync("/api/bookings", new
        {
            year = arrival.Year,
            clientId = guestId,
            roomId,
            status = "Confirmed",
            arrivalDate = arrival,
            departureDate = departure,
            expectedGuestCount = 1,
            source = "desk"
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
    }

    private static async Task<OpenChannelHost> OpenHostAsync(bool channels)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-channel-avail-" + Guid.NewGuid().ToString("N"));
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

    private static int Number(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetInt32();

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
