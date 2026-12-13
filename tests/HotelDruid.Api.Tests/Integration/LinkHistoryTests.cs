using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class LinkHistoryTests
{
    private const string Secret = "test-secret";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Existing_records_move_once_when_the_desk_asks_to_send_history()
    {
        await using var publisher = await HotelNode.Start(18791);
        await using var desk = await HotelNode.Start(18792);
        await Save(publisher, Settings("publisher", "publisher", ""));

        var roomId = await CreateRoom(desk);
        var clientId = await CreateClient(desk);
        var stayId = await CreateStay(desk, roomId, clientId);
        var localLines = await Ledger(desk, stayId);
        Assert.NotEmpty(localLines);
        Assert.False(Directory.Exists(Path.Combine(desk.Root, "link")));

        await Save(desk, Settings("subscriber", "desk", publisher.Url));
        var before = await Sync(desk);
        Assert.Equal("off", before.History);
        Assert.Empty(await Rooms(publisher));

        var sending = Settings("subscriber", "desk", publisher.Url);
        sending.SendHistory = true;
        await Save(desk, sending);
        var offered = await Sync(desk);
        Assert.Equal("sent", offered.History);
        Assert.Equal(1 + 1 + 1 + localLines.Count, offered.HistoryOffered);
        Assert.Contains(await Rooms(publisher), room => room.Id == roomId && room.Name == "History-1");
        Assert.Contains(await Clients(publisher), client => client.Id == clientId);
        Assert.Contains(await Bookings(publisher), stay => stay.Id == stayId);
        var remoteLines = await Ledger(publisher, stayId);
        Assert.Equal(localLines.Select(line => line.Id).OrderBy(id => id), remoteLines.Select(line => line.Id).OrderBy(id => id));

        var again = await Sync(desk);
        Assert.Equal(offered.Head, again.Head);
        Assert.Equal(offered.HistoryOffered, again.HistoryOffered);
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

    private static async Task<LinkStatus> Sync(HotelNode node)
    {
        var response = await node.Http.PostAsync("/api/link/sync", JsonContent.Create(new { }));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<LinkStatus>(body, Json)!;
    }

    private static async Task<string> CreateRoom(HotelNode node)
    {
        var response = await node.Http.PostAsJsonAsync("/api/rooms", new { Name = "History-1", Capacity = 2, HouseNumber = "East" });
        return await Id(response);
    }

    private static async Task<string> CreateClient(HotelNode node)
    {
        var response = await node.Http.PostAsJsonAsync("/api/clients", new { LastName = "Rossi", FirstName = "Anna" });
        return await Id(response);
    }

    private static async Task<string> CreateStay(HotelNode node, string roomId, string clientId)
    {
        var response = await node.Http.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2026,
            ClientId = clientId,
            RoomId = roomId,
            Status = "Confirmed",
            ArrivalDate = "2026-12-12",
            DepartureDate = "2026-12-15",
            PrepaidAmount = 100
        });
        return await Id(response);
    }

    private static async Task<List<IdRow>> Rooms(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/rooms", Json) ?? new();

    private static async Task<List<IdRow>> Clients(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/clients", Json) ?? new();

    private static async Task<List<IdRow>> Bookings(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/bookings?year=2026", Json) ?? new();

    private static async Task<List<IdRow>> Ledger(HotelNode node, string bookingId)
        => await node.Http.GetFromJsonAsync<List<IdRow>>($"/api/ledger/lines?from=2020-01-01&to=2030-01-01&bookingId={bookingId}", Json) ?? new();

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
        public string? Name { get; set; }
    }
}
