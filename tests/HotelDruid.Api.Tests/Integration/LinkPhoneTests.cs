using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services.Link;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class LinkPhoneTests
{
    private const string Secret = "test-secret";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task A_phone_keeps_its_building_and_asks_the_publisher_for_an_older_stay()
    {
        for (var attempt = 1; attempt <= 20; attempt++)
            await PhoneKeepsItsBuildingAndAsksForAnOlderStay();
    }

    private static async Task PhoneKeepsItsBuildingAndAsksForAnOlderStay()
    {
        await using var publisher = await HotelNode.Start();
        await using var phone = await HotelNode.Start();
        await Save(publisher, Settings("publisher", "publisher", "", "full"));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var east = await CreateRoom(publisher, "East-1", "East");
        var west = await CreateRoom(publisher, "West-1", "West");
        var rossi = await CreateClient(publisher, "Rossi");
        var bianchi = await CreateClient(publisher, "Bianchi");
        var older = await CreateStay(publisher, east, bianchi, today.AddDays(-20), today.AddDays(-10), 0);
        var previous = await CreateStay(publisher, east, rossi, today.AddDays(-8), today.AddDays(-1), 0);
        var current = await CreateStay(publisher, east, rossi, today.AddDays(-1), today.AddDays(3), 50);
        var upcoming = await CreateStay(publisher, east, rossi, today.AddDays(5), today.AddDays(8), 0);
        var westStay = await CreateStay(publisher, west, rossi, today.AddDays(1), today.AddDays(4), 0);
        Assert.NotEmpty(await Ledger(publisher, current));

        await Save(phone, Settings("subscriber", "phone", publisher.Url, "phone", "East"));
        await Sync(phone);

        var rooms = await Rooms(phone);
        Assert.Contains(rooms, room => room.Id == east);
        Assert.DoesNotContain(rooms, room => room.Id == west);
        var guests = await Clients(phone);
        Assert.Contains(guests, guest => guest.Id == rossi);
        Assert.Contains(guests, guest => guest.Id == bianchi);
        var local = await Bookings(phone);
        Assert.Contains(local, stay => stay.Id == previous);
        Assert.Contains(local, stay => stay.Id == current);
        Assert.Contains(local, stay => stay.Id == upcoming);
        Assert.DoesNotContain(local, stay => stay.Id == older);
        Assert.DoesNotContain(local, stay => stay.Id == westStay);
        Assert.Empty(await Ledger(phone, current));

        var found = await phone.Http.GetFromJsonAsync<List<IdRow>>($"/api/bookings?clientId={bianchi}", Json);
        Assert.Contains(found!, stay => stay.Id == older);
        Assert.DoesNotContain(await Bookings(phone), stay => stay.Id == older);

        await Save(phone, Settings("subscriber", "phone", publisher.Url, "full", "East"));
        await Sync(phone);
        Assert.Contains(await Bookings(phone), stay => stay.Id == older);

        await Save(phone, Settings("subscriber", "phone", publisher.Url, "phone", "East"));
        await Sync(phone);
        Assert.DoesNotContain(await Bookings(phone), stay => stay.Id == older);
        found = await phone.Http.GetFromJsonAsync<List<IdRow>>($"/api/bookings?clientId={bianchi}", Json);
        Assert.Contains(found!, stay => stay.Id == older);
    }

    [Fact]
    public async Task A_guest_missing_on_the_desk_is_fetched_by_name_and_can_be_booked()
    {
        await using var publisher = await HotelNode.Start();
        await using var phone = await HotelNode.Start();
        await Save(publisher, Settings("publisher", "publisher", "", "full"));
        var east = await CreateRoom(publisher, "East-1", "East");
        await Save(phone, Settings("subscriber", "phone", publisher.Url, "phone", "East"));
        await Sync(phone);
        await WaitForSubscriberPause(phone, publisher);

        var verdi = await CreateClient(publisher, "Verdi");
        Assert.DoesNotContain(await Clients(phone), guest => guest.Id == verdi);

        var found = await phone.Http.GetFromJsonAsync<List<IdRow>>("/api/clients?lastName=Verdi", Json);
        Assert.Contains(found!, guest => guest.Id == verdi);
        Assert.Contains(await Clients(phone), guest => guest.Id == verdi);
        var one = await phone.Http.GetFromJsonAsync<IdRow>($"/api/clients/{verdi}", Json);
        Assert.Equal(verdi, one!.Id);
        var neri = await CreateClient(publisher, "Neri");
        var byId = await phone.Http.GetFromJsonAsync<IdRow>($"/api/clients/{neri}", Json);
        Assert.Equal(neri, byId!.Id);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var stay = await CreateStay(phone, east, verdi, today.AddDays(5), today.AddDays(8), 0);
        var queued = Queued(phone);
        Assert.Contains("bookings", queued);
        Assert.DoesNotContain("clients", queued);
        await Sync(phone);
        Assert.Contains(await Bookings(publisher), booking => booking.Id == stay);
        var guests = await Clients(publisher);
        Assert.Equal(2, guests.Count);
        Assert.Contains(guests, guest => guest.Id == verdi);
        Assert.Contains(guests, guest => guest.Id == neri);
    }

    private static List<string> Queued(HotelNode node)
    {
        var dir = Path.Combine(node.Root, "link", "outbox");
        if (!Directory.Exists(dir))
            return new List<string>();
        var names = new List<string>();
        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            var item = JsonSerializer.Deserialize<LinkOutboxItem>(File.ReadAllText(file), Json);
            if (!string.IsNullOrWhiteSpace(item?.Envelope.Collection))
                names.Add(item.Envelope.Collection);
        }

        return names;
    }

    private static LinkSettings Settings(string role, string nodeId, string publisherUrl, string view, string? house = null) => new()
    {
        Enabled = true,
        Role = role,
        NodeId = nodeId,
        PublisherUrl = publisherUrl,
        Token = Secret,
        View = view,
        Houses = string.IsNullOrWhiteSpace(house) ? new List<string>() : new List<string> { house },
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

    /// <summary>
    /// The phone copies every client the feed delivers. A guest created while the
    /// background poll is open therefore lands on the desk before the test can
    /// ask for that guest by name. A new East room wakes a poll that is already
    /// waiting. After that poll finishes, the worker waits PollSeconds, so the
    /// guest created next stays off the phone until the name search fetches it.
    /// </summary>
    private static async Task WaitForSubscriberPause(HotelNode phone, HotelNode publisher)
    {
        var waitStarted = DateTimeOffset.UtcNow;
        var marker = await CreateRoom(publisher, "East-pause", "East");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var status = await phone.Http.GetFromJsonAsync<LinkStatus>("/api/link/status", Json);
            Assert.NotNull(status);
            if (!status.SubscriberBusy)
            {
                if ((await Rooms(phone)).Any(room => room.Id == marker))
                    return;
                if (status.LastCycleFinishedAt is DateTimeOffset finished
                    && (finished >= waitStarted || waitStarted - finished < TimeSpan.FromMinutes(30)))
                    return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("The phone subscriber did not finish its poll before the guest was created.");
    }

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

    private static async Task<string> CreateStay(HotelNode node, string roomId, string clientId, DateOnly arrival, DateOnly departure, double prepaid)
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
        return await Id(response);
    }

    private static async Task<List<IdRow>> Rooms(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/rooms", Json) ?? new();

    private static async Task<List<IdRow>> Clients(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/clients", Json) ?? new();

    private static async Task<List<IdRow>> Bookings(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/bookings", Json) ?? new();

    private static async Task<List<IdRow>> Ledger(HotelNode node, string bookingId)
        => await node.Http.GetFromJsonAsync<List<IdRow>>($"/api/ledger/lines?from=2020-01-01&to=2035-01-01&bookingId={bookingId}", Json) ?? new();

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
