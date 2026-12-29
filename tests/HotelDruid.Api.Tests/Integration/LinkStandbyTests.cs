using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class LinkStandbyTests
{
    private const string Secret = "test-secret";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task A_hot_standby_keeps_the_feed_and_takes_over_through_the_api()
    {
        await using var publisher = await HotelNode.Start();
        await using var standby = await HotelNode.Start();
        await using var desk = await HotelNode.Start();
        await Save(publisher, Settings("publisher", "publisher", "", false));
        await Save(standby, Settings("subscriber", "standby", publisher.Url, false));
        await Save(desk, Settings("subscriber", "desk", publisher.Url, false));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var room = await CreateRoom(publisher, "East-1", "East");
        var guest = await CreateClient(publisher, "Verdi");
        await CreateStay(publisher, room, guest, today.AddDays(1), today.AddDays(4));
        await Sync(standby);
        await Sync(desk);

        var caughtUp = await Status(standby);
        Assert.False(caughtUp.Standby);
        Assert.True(caughtUp.UpstreamHead > 0);
        Assert.Equal(0, caughtUp.Head);
        Assert.Equal(caughtUp.UpstreamHead, (await Status(desk)).Cursor);

        await Save(standby, Settings("subscriber", "standby", publisher.Url, true));
        var early = await standby.Http.PostAsync("/api/link/promote", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.Equal("subscriber", (await Status(standby)).Role);

        var ready = await WaitUntilCaughtUp(standby);
        Assert.True(ready.Standby);
        Assert.Equal(ready.UpstreamHead, ready.Head);
        Assert.Equal(ready.Head, ready.Cursor);
        Assert.True(Directory.GetFiles(Path.Combine(standby.Root, "link", "feed"), "*.json", SearchOption.AllDirectories).Length > 0);
        Assert.False(Directory.Exists(Path.Combine(desk.Root, "link", "feed")));

        var refused = await desk.Http.PostAsync("/api/link/promote", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var promoted = await standby.Http.PostAsync("/api/link/promote", JsonContent.Create(new { }));
        var promotedBody = await promoted.Content.ReadAsStringAsync();
        Assert.True(promoted.IsSuccessStatusCode, promotedBody);
        var host = await Status(standby);
        Assert.Equal("publisher", host.Role);
        Assert.False(host.Standby);
        Assert.Equal(ready.Head, host.Head);

        await Save(desk, Settings("subscriber", "desk", standby.Url, false));
        var later = await CreateStay(standby, room, guest, today.AddDays(10), today.AddDays(12));
        await Sync(desk);
        var followed = await Status(desk);
        Assert.True(followed.Cursor > ready.Head);
        Assert.Contains(await Bookings(desk), stay => stay.Id == later);

        var fromDesk = await CreateStay(desk, room, guest, today.AddDays(20), today.AddDays(22));
        await Sync(desk);
        Assert.Contains(await Bookings(standby), stay => stay.Id == fromDesk);
        Assert.Equal((await Status(standby)).Head, (await Status(desk)).Cursor);
    }

    private static LinkSettings Settings(string role, string nodeId, string publisherUrl, bool standby) => new()
    {
        Enabled = true,
        Role = role,
        NodeId = nodeId,
        PublisherUrl = publisherUrl,
        Token = Secret,
        Standby = standby,
        AckTimeoutSeconds = 5,
        PollSeconds = 3600,
        AliveWindowSeconds = 60
    };

    private static async Task Save(HotelNode node, LinkSettings settings)
    {
        var response = await node.Http.PutAsJsonAsync("/api/link/settings", settings, Json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
    }

    private static async Task Sync(HotelNode node)
    {
        var response = await node.Http.PostAsync("/api/link/sync", JsonContent.Create(new { }));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
    }

    private static async Task<LinkStatus> WaitUntilCaughtUp(HotelNode node)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        LinkStatus status = await Status(node);
        while (DateTime.UtcNow < deadline)
        {
            await Sync(node);
            status = await Status(node);
            if (status.Standby && status.Head > 0 && status.Head == status.Cursor && status.UpstreamHead == status.Head)
                return status;
        }

        return status;
    }

    private static async Task<LinkStatus> Status(HotelNode node)
        => (await node.Http.GetFromJsonAsync<LinkStatus>("/api/link/status", Json))!;

    private static async Task<string> CreateRoom(HotelNode node, string name, string house)
    {
        var response = await node.Http.PostAsJsonAsync("/api/rooms", new { Name = name, Capacity = 2, HouseNumber = house });
        return await Id(response);
    }

    private static async Task<string> CreateClient(HotelNode node, string lastName)
    {
        var response = await node.Http.PostAsJsonAsync("/api/clients", new { LastName = lastName });
        return await Id(response);
    }

    private static async Task<string> CreateStay(HotelNode node, string roomId, string clientId, DateOnly arrival, DateOnly departure)
    {
        var response = await node.Http.PostAsJsonAsync("/api/bookings", new
        {
            Year = arrival.Year,
            ClientId = clientId,
            RoomId = roomId,
            Status = "Confirmed",
            ArrivalDate = arrival.ToString("yyyy-MM-dd"),
            DepartureDate = departure.ToString("yyyy-MM-dd"),
            PrepaidAmount = 0
        });
        return await Id(response);
    }

    private static async Task<List<IdRow>> Bookings(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/bookings", Json) ?? new();

    private static async Task<string> Id(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("Id").GetString()!;
    }

    private sealed class IdRow
    {
        public string? Id { get; set; }
    }
}
