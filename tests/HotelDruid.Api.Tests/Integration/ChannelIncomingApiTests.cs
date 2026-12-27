using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Channels;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelIncomingApiTests
{
    [Fact]
    public async Task Feature_off_refuses_incoming_reservations()
    {
        await using var host = await OpenHostAsync(channels: false);
        var list = await host.Client.GetAsync("/api/channels/reservations");
        Assert.Equal(HttpStatusCode.Conflict, list.StatusCode);
        var posted = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            lastName = "Rossi",
            arrival = "2027-06-01",
            departure = "2027-06-03",
            bookingReference = "OFF-1"
        });
        Assert.Equal(HttpStatusCode.Conflict, posted.StatusCode);
    }

    [Fact]
    public async Task Tick_saves_a_stand_in_reservation_on_the_shared_booking_path()
    {
        await using var host = await OpenHostAsync(channels: true);
        var catalog = await SeedCatalogAsync(host.Client);

        var queued = await host.Client.PostAsJsonAsync("/api/channels/stand-in/requests", new
        {
            lastName = "Rossi",
            firstName = "Ada",
            email = "ada@example.test",
            arrival = "2027-06-01",
            departure = "2027-06-03",
            bookingReference = "SI-300",
            offerId = catalog.OfferId,
            guests = 2,
            kind = "reservation"
        });
        Assert.True(queued.IsSuccessStatusCode, await queued.Content.ReadAsStringAsync());

        var tick = await host.Client.SendAsync(AgentTick());
        var tickBody = await tick.Content.ReadAsStringAsync();
        Assert.True(tick.IsSuccessStatusCode, tickBody);

        var reservations = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/reservations");
        Assert.Equal(1, reservations.GetArrayLength());
        var row = reservations[0];
        Assert.Equal("SI-300", Text(row, "BookingReference"));
        Assert.Equal("waiting", Text(row, "Status"));
        Assert.Equal(catalog.Room1, Text(row, "RoomId"));
        var bookingId = Text(row, "BookingId");
        Assert.False(string.IsNullOrWhiteSpace(bookingId));
        Assert.False(string.IsNullOrWhiteSpace(Text(row, "ConfirmationCode")));
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "channel_deliveries", Text(row, "Id") + ".json")));

        var bookings = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        var stay = bookings.EnumerateArray().First(item => Text(item, "Id") == bookingId);
        Assert.Equal("Incoming", Text(stay, "Status"));
        Assert.Equal("stand-in", Text(stay, "Source"));
        Assert.Equal("SI-300", Text(stay, "ExternalReference"));
        Assert.Equal(catalog.Room1, Text(stay, "RoomId"));

        var availability = await host.Client.GetAsync("/api/channels/availability?channelId=stand-in&from=2027-06-01&to=2027-06-03");
        var availabilityBody = await availability.Content.ReadAsStringAsync();
        Assert.True(availability.IsSuccessStatusCode, availabilityBody);
        using var availabilityDoc = JsonDocument.Parse(availabilityBody);
        var sets = availabilityDoc.RootElement.GetProperty(Name(availabilityDoc.RootElement, "Sets"));
        Assert.Equal(1, sets.GetArrayLength());
        var offers = sets[0].GetProperty(Name(sets[0], "Offers"));
        Assert.Equal(1, offers.GetArrayLength());
        var nights = offers[0].GetProperty(Name(offers[0], "Nights"));
        Assert.Equal(2, nights.GetArrayLength());
        Assert.Equal(1, Number(nights[0], "FreeRooms"));
    }

    [Fact]
    public async Task Repeat_reference_does_not_create_a_second_stay()
    {
        await using var host = await OpenHostAsync(channels: true);
        var catalog = await SeedCatalogAsync(host.Client);
        var payload = new
        {
            lastName = "Bianchi",
            arrival = "2027-07-01",
            departure = "2027-07-03",
            bookingReference = "SI-301",
            offerId = catalog.OfferId,
            kind = "reservation"
        };

        var first = await host.Client.PostAsJsonAsync("/api/channels/reservations", payload);
        var firstBody = await first.Content.ReadAsStringAsync();
        Assert.True(first.IsSuccessStatusCode, firstBody);
        using var firstDoc = JsonDocument.Parse(firstBody);
        var bookingId = Text(firstDoc.RootElement, "BookingId");

        var second = await host.Client.PostAsJsonAsync("/api/channels/reservations", payload);
        var secondBody = await second.Content.ReadAsStringAsync();
        Assert.True(second.IsSuccessStatusCode, secondBody);
        using var secondDoc = JsonDocument.Parse(secondBody);
        Assert.Equal(bookingId, Text(secondDoc.RootElement, "BookingId"));
        Assert.True(Flag(secondDoc.RootElement, "Duplicate"));

        var bookings = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        Assert.Equal(1, bookings.EnumerateArray().Count(item => Text(item, "ExternalReference") == "SI-301"));
    }

    [Fact]
    public async Task Modification_updates_the_existing_stay_and_cancellation_releases_the_room()
    {
        await using var host = await OpenHostAsync(channels: true);
        var catalog = await SeedCatalogAsync(host.Client);

        var created = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            id = "new-si-304",
            lastName = "Bianchi",
            firstName = "Ada",
            arrival = "2027-07-01",
            departure = "2027-07-03",
            bookingReference = "SI-304",
            offerId = catalog.OfferId,
            guests = 2,
            kind = "reservation"
        });
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, createdBody);
        using var createdDoc = JsonDocument.Parse(createdBody);
        var bookingId = Text(createdDoc.RootElement, "BookingId");
        var roomId = Text(createdDoc.RootElement, "RoomId");
        Assert.False(string.IsNullOrWhiteSpace(bookingId));

        var modified = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            id = "mod-si-304",
            lastName = "Bianchi",
            firstName = "Ada",
            arrival = "2027-07-02",
            departure = "2027-07-05",
            bookingReference = "SI-304",
            offerId = catalog.OfferId,
            guests = 2,
            kind = "reservation",
            eventName = "modified",
            @event = "modified"
        });
        var modifiedBody = await modified.Content.ReadAsStringAsync();
        Assert.True(modified.IsSuccessStatusCode, modifiedBody);
        using var modifiedDoc = JsonDocument.Parse(modifiedBody);
        Assert.Equal(bookingId, Text(modifiedDoc.RootElement, "BookingId"));
        Assert.Equal("2027-07-02", Text(modifiedDoc.RootElement, "Arrival"));
        Assert.Equal("2027-07-05", Text(modifiedDoc.RootElement, "Departure"));
        Assert.False(Flag(modifiedDoc.RootElement, "Duplicate"));

        var afterModify = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        var stays = afterModify.EnumerateArray().Where(item => Text(item, "ExternalReference") == "SI-304").ToList();
        Assert.Single(stays);
        Assert.Equal(bookingId, Text(stays[0], "Id"));
        Assert.Equal("2027-07-02", Day(stays[0], "ArrivalDate"));
        Assert.Equal("2027-07-05", Day(stays[0], "DepartureDate"));
        Assert.Equal(roomId, Text(stays[0], "RoomId"));

        var cancelled = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            id = "can-si-304",
            lastName = "Bianchi",
            arrival = "2027-07-02",
            departure = "2027-07-05",
            bookingReference = "SI-304",
            offerId = catalog.OfferId,
            kind = "reservation",
            @event = "cancelled"
        });
        var cancelledBody = await cancelled.Content.ReadAsStringAsync();
        Assert.True(cancelled.IsSuccessStatusCode, cancelledBody);
        using var cancelledDoc = JsonDocument.Parse(cancelledBody);
        Assert.Equal("cancelled", Text(cancelledDoc.RootElement, "Status"));
        Assert.Equal(bookingId, Text(cancelledDoc.RootElement, "BookingId"));

        var afterCancel = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        Assert.DoesNotContain(afterCancel.EnumerateArray(), item => Text(item, "Id") == bookingId);
        var archived = await host.Client.GetFromJsonAsync<JsonElement>("/api/cancelled-bookings?year=2027");
        Assert.Contains(archived.EnumerateArray(), item => Text(item, "BookingId") == bookingId);

        var availability = await host.Client.GetAsync("/api/channels/availability?channelId=stand-in&from=2027-07-02&to=2027-07-05");
        var availabilityBody = await availability.Content.ReadAsStringAsync();
        Assert.True(availability.IsSuccessStatusCode, availabilityBody);
        using var availabilityDoc = JsonDocument.Parse(availabilityBody);
        var sets = availabilityDoc.RootElement.GetProperty(Name(availabilityDoc.RootElement, "Sets"));
        var offers = sets[0].GetProperty(Name(sets[0], "Offers"));
        var nights = offers[0].GetProperty(Name(offers[0], "Nights"));
        Assert.Equal(2, Number(nights[0], "FreeRooms"));
    }

    [Fact]
    public async Task Multi_room_reservation_creates_one_stay_group_and_cancel_releases_every_room()
    {
        await using var host = await OpenHostAsync(channels: true);
        var catalog = await SeedCatalogAsync(host.Client);

        var created = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            id = "group-si-305",
            lastName = "Rossi",
            firstName = "Ada",
            arrival = "2027-07-10",
            departure = "2027-07-12",
            bookingReference = "SI-305",
            offerId = catalog.OfferId,
            guests = 2,
            kind = "reservation",
            rooms = new[]
            {
                new { index = 1, bookingReference = "room-a", arrival = "2027-07-10", departure = "2027-07-12", guests = 2, offerId = catalog.OfferId },
                new { index = 2, bookingReference = "room-b", arrival = "2027-07-10", departure = "2027-07-12", guests = 1, offerId = catalog.OfferId }
            }
        });
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, createdBody);

        var bookings = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        var stays = bookings.EnumerateArray().Where(item => Text(item, "ExternalReference") == "SI-305").ToList();
        Assert.Equal(2, stays.Count);
        Assert.All(stays, stay => Assert.Equal("SI-305", Text(stay, "GroupCode")));
        Assert.Equal(2, stays.Select(stay => Text(stay, "RoomId")).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var cancelled = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            id = "group-si-305-cancel",
            lastName = "Rossi",
            arrival = "2027-07-10",
            departure = "2027-07-12",
            bookingReference = "SI-305",
            offerId = catalog.OfferId,
            kind = "reservation",
            @event = "cancelled"
        });
        var cancelledBody = await cancelled.Content.ReadAsStringAsync();
        Assert.True(cancelled.IsSuccessStatusCode, cancelledBody);

        var afterCancel = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        Assert.DoesNotContain(afterCancel.EnumerateArray(), item => Text(item, "ExternalReference") == "SI-305");
        var archived = await host.Client.GetFromJsonAsync<JsonElement>("/api/cancelled-bookings?year=2027");
        Assert.Equal(2, archived.EnumerateArray().Count(item => stays.Any(stay => Text(stay, "Id") == Text(item, "BookingId"))));
    }

    [Fact]
    public async Task Taken_rooms_leave_the_reservation_on_received_without_a_room()
    {
        await using var host = await OpenHostAsync(channels: true);
        var catalog = await SeedCatalogAsync(host.Client);
        await CreateStayAsync(host.Client, catalog.Room1, new DateOnly(2027, 8, 1), new DateOnly(2027, 8, 4));
        await CreateStayAsync(host.Client, catalog.Room2, new DateOnly(2027, 8, 1), new DateOnly(2027, 8, 4));

        var posted = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            lastName = "Neri",
            arrival = "2027-08-02",
            departure = "2027-08-03",
            bookingReference = "SI-302",
            offerId = catalog.OfferId
        });
        var body = await posted.Content.ReadAsStringAsync();
        Assert.True(posted.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("conflict", Text(doc.RootElement, "Status"));
        Assert.True(string.IsNullOrWhiteSpace(Text(doc.RootElement, "RoomId")));
        var bookingId = Text(doc.RootElement, "BookingId");

        var bookings = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        var stay = bookings.EnumerateArray().First(item => Text(item, "Id") == bookingId);
        Assert.Equal("Incoming", Text(stay, "Status"));
        Assert.True(string.IsNullOrWhiteSpace(Text(stay, "RoomId")));
    }

    [Fact]
    public async Task Instant_booking_is_confirmed_when_approval_is_off()
    {
        await using var host = await OpenHostAsync(channels: true);
        var catalog = await SeedCatalogAsync(host.Client);
        var channel = await host.Client.PostAsJsonAsync("/api/channels", new
        {
            id = "stand-in",
            name = "Stand-in",
            connector = "stand-in",
            enabled = true,
            needsApproval = false
        });
        Assert.True(channel.IsSuccessStatusCode, await channel.Content.ReadAsStringAsync());

        var posted = await host.Client.PostAsJsonAsync("/api/channels/reservations", new
        {
            lastName = "Verdi",
            arrival = "2027-09-10",
            departure = "2027-09-12",
            bookingReference = "SI-303",
            offerId = catalog.OfferId,
            kind = "booking"
        });
        var body = await posted.Content.ReadAsStringAsync();
        Assert.True(posted.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("confirmed", Text(doc.RootElement, "Status"));
        var bookingId = Text(doc.RootElement, "BookingId");

        var bookings = await host.Client.GetFromJsonAsync<JsonElement>("/api/bookings?year=2027");
        var stay = bookings.EnumerateArray().First(item => Text(item, "Id") == bookingId);
        Assert.Equal("Confirmed", Text(stay, "Status"));
        Assert.Equal(catalog.Room1, Text(stay, "RoomId"));
    }

    private static async Task<(string Room1, string Room2, string OfferId)> SeedCatalogAsync(HttpClient client)
    {
        var room1 = await CreateRoomAsync(client, "701", 2);
        var room2 = await CreateRoomAsync(client, "702", 2);
        var rack = await CreateTariffAsync(client, "Rack 701", "Daily");
        await AssignAsync(client, rack, room1);
        await AssignAsync(client, rack, room2);
        var typeId = await CreateTypeAsync(client, "Double 701", room1, room2);
        var offerId = await CreateOfferAsync(client, "Rack 701", typeId, rack);
        var saved = await client.PostAsJsonAsync("/api/channels/sets", new
        {
            name = "Stand-in rack",
            channelId = "stand-in",
            offerIds = new[] { offerId },
            enabled = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        return (room1, room2, offerId);
    }

    private static HttpRequestMessage AgentTick()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/channels/agent/tick");
        request.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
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
        var guestResponse = await client.PostAsJsonAsync("/api/clients", new { lastName = "Taken" });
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
        var root = Path.Combine(Path.GetTempPath(), "api-channel-in-" + Guid.NewGuid().ToString("N"));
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

    private static int Number(JsonElement element, string pascal)
        => element.GetProperty(Name(element, pascal)).GetInt32();

    private static string? Text(JsonElement element, string pascal)
    {
        if (!element.TryGetProperty(Name(element, pascal), out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        return value.GetString();
    }

    private static string? Day(JsonElement element, string pascal)
    {
        var text = Text(element, pascal);
        return string.IsNullOrWhiteSpace(text) ? text : text[..Math.Min(10, text.Length)];
    }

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
