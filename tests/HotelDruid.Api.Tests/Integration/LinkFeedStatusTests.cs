using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class LinkFeedStatusTests
{
    private const string Secret = "test-secret";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task The_desk_page_shows_who_is_connected_and_where_they_are_in_the_feed()
    {
        await using var publisher = await HotelNode.Start();
        await using var north = await HotelNode.Start();
        await using var east = await HotelNode.Start();
        await Save(publisher, Settings("publisher", "publisher", ""));
        Assert.Empty((await Status(publisher)).Subscribers);

        await Save(north, Settings("subscriber", "north", publisher.Url));
        await Save(east, Settings("subscriber", "east", publisher.Url));

        // Saving subscriber settings starts LinkWorker. The first cycle heartbeats
        // the publisher, so the desk lists the peer before any explicit sync.
        var before = await WaitUntil(publisher, status => HasPeers(status, "north", "east"),
            "The publisher did not list the subscribers after they were enabled.");
        Assert.All(before.Subscribers, peer => Assert.Equal(0, peer.Sequence));
        Assert.Null((await Status(north)).LastDataAt);
        Assert.Null((await Status(east)).LastDataAt);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var room = await CreateRoom(publisher, "East-1", "East");
        var guest = await CreateClient(publisher, "Verdi");
        await CreateStay(publisher, room, guest, today.AddDays(1), today.AddDays(4), 0);

        await Sync(north);
        await Sync(east);

        var host = await WaitUntil(publisher, status =>
                status.Head > 0
                && status.Subscribers.Count == 2
                && status.Subscribers.All(peer => peer.Sequence == status.Head),
            "The publisher did not record both subscribers at the feed head.");
        var northDesk = await WaitUntil(north, status => status.Cursor == host.Head && status.LastDataAt is not null,
            "The north desk did not catch up to the feed.");
        var eastDesk = await WaitUntil(east, status => status.Cursor == host.Head && status.LastDataAt is not null,
            "The east desk did not catch up to the feed.");
        Assert.Equal(2, host.Subscribers.Count);
        Assert.True(host.Head > 0);
        Assert.Equal(host.Head, northDesk.Cursor);
        Assert.Equal(host.Head, eastDesk.Cursor);
        Assert.NotNull(northDesk.LastDataAt);
        Assert.NotNull(eastDesk.LastDataAt);
        foreach (var peer in host.Subscribers)
        {
            Assert.Contains(peer.NodeId, new[] { "north", "east" });
            Assert.True(peer.Alive);
            Assert.Equal(host.Head, peer.Sequence);
        }

        await WaitUntilIdle(north);
        var marked = (await Status(north)).LastDataAt;
        await Sync(north);
        var quiet = await Status(north);
        Assert.Equal(marked, quiet.LastDataAt);
        Assert.Equal(host.Head, quiet.Cursor);
        var still = await Status(publisher);
        Assert.Equal(host.Head, still.Subscribers.Single(peer => peer.NodeId == "north").Sequence);
    }

    private static bool HasPeers(LinkStatus status, params string[] nodeIds) =>
        nodeIds.All(id => status.Subscribers.Any(peer => peer.NodeId == id && peer.Alive));

    private static async Task<LinkStatus> WaitUntil(HotelNode node, Func<LinkStatus, bool> ready, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var status = await Status(node);
        while (DateTime.UtcNow < deadline)
        {
            if (ready(status))
                return status;
            await Task.Delay(25);
            status = await Status(node);
        }

        Assert.Fail(failure);
        return status;
    }

    private static async Task WaitUntilIdle(HotelNode node)
    {
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            var status = await Status(node);
            if (!status.SubscriberBusy)
                return;
            await Task.Delay(25);
        }

        Assert.Fail("The subscriber poll did not finish before the quiet sync.");
    }

    private static LinkSettings Settings(string role, string nodeId, string publisherUrl) => new()
    {
        Enabled = true,
        Role = role,
        NodeId = nodeId,
        PublisherUrl = publisherUrl,
        Token = Secret,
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

    private static async Task CreateStay(HotelNode node, string roomId, string clientId, DateOnly arrival, DateOnly departure, double prepaid)
    {
        var response = await node.Http.PostAsJsonAsync("/api/bookings", new
        {
            Year = arrival.Year,
            ClientId = clientId,
            RoomId = roomId,
            Status = "Confirmed",
            ArrivalDate = arrival.ToString("yyyy-MM-dd"),
            DepartureDate = departure.ToString("yyyy-MM-dd"),
            PrepaidAmount = prepaid
        });
        await Id(response);
    }

    private static async Task<string> Id(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("Id").GetString()!;
    }
}
