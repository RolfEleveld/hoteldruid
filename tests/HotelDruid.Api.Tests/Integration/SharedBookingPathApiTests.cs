using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class SharedBookingPathApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true
    };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-shared-booking-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task Desk_create_refuses_an_overlapping_room()
    {
        var room = await CreateRoomAsync("101");
        var guest = await CreateGuestAsync("Adler");
        var first = await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 4));
        Assert.True(first.ConfirmationNumber is > 0);
        Assert.Equal(HotelDruid.Shared.ConfirmationCode.Format(first.ConfirmationNumber!.Value), first.ConfirmationCode);

        var overlap = await PostStayAsync(guest, room, "Confirmed", new DateOnly(2027, 3, 3), new DateOnly(2027, 3, 6));
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
    }

    [Fact]
    public async Task Desk_update_refuses_an_overlapping_room()
    {
        var room = await CreateRoomAsync("102");
        var other = await CreateRoomAsync("103");
        var guest = await CreateGuestAsync("Berg");
        await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 4));
        var moving = await CreateStayAsync(guest, other, "Confirmed", new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 4));

        var update = await _client.PutAsJsonAsync($"/api/bookings/{moving.Year}/{moving.Id}", moving with { RoomId = room }, Json);
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
    }

    [Fact]
    public async Task Move_still_refuses_an_overlapping_destination()
    {
        var from = await CreateRoomAsync("201");
        var to = await CreateRoomAsync("202");
        var guest = await CreateGuestAsync("Keller");
        var stay = await CreateStayAsync(guest, from, "Confirmed", new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 5));
        await CreateStayAsync(guest, to, "Confirmed", new DateOnly(2027, 5, 3), new DateOnly(2027, 5, 6));

        var move = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.Id}/move", new BookingMoveRequest(new DateOnly(2027, 5, 3), to, "Move", null), Json);
        Assert.Equal(HttpStatusCode.Conflict, move.StatusCode);
    }

    [Fact]
    public async Task Incoming_with_a_room_blocks_the_desk_and_group_confirm_checks_overlap()
    {
        var room = await CreateRoomAsync("301");
        var guest = await CreateGuestAsync("Frei");
        await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 4));
        var incoming = await PostStayAsync(guest, room, "Incoming", new DateOnly(2027, 6, 2), new DateOnly(2027, 6, 5), groupCode: "party-1");
        Assert.Equal(HttpStatusCode.Conflict, incoming.StatusCode);

        var waiting = await CreateStayAsync(guest, room: null, "Incoming", new DateOnly(2027, 6, 2), new DateOnly(2027, 6, 5), groupCode: "party-1");
        var assigned = await _client.PutAsJsonAsync($"/api/bookings/{waiting.Year}/{waiting.Id}", waiting with { RoomId = room }, Json);
        Assert.Equal(HttpStatusCode.Conflict, assigned.StatusCode);

        var openRoom = await CreateRoomAsync("302");
        var grouped = await CreateStayAsync(guest, openRoom, "Incoming", new DateOnly(2027, 6, 2), new DateOnly(2027, 6, 5), groupCode: "party-2");
        var confirm = await _client.PostAsync("/api/bookings/groups/party-2/confirm", null);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal("Confirmed", (await GetStayAsync(grouped.Id!)).Status);
    }

    [Fact]
    public async Task Received_confirm_refuses_overlap_and_decline_frees_the_wait()
    {
        var room = await CreateRoomAsync("401");
        var guest = await CreateGuestAsync("Nacht");
        await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 7, 1), new DateOnly(2027, 7, 4));
        var incoming = await CreateStayAsync(guest, room: null, "Incoming", new DateOnly(2027, 7, 2), new DateOnly(2027, 7, 5));
        var placed = await _client.PutAsJsonAsync($"/api/bookings/{incoming.Year}/{incoming.Id}", incoming with { RoomId = room }, Json);
        Assert.Equal(HttpStatusCode.Conflict, placed.StatusCode);

        var freeRoom = await CreateRoomAsync("402");
        var ready = await CreateStayAsync(guest, freeRoom, "Incoming", new DateOnly(2027, 7, 2), new DateOnly(2027, 7, 5));
        var declined = await _client.PostAsync($"/api/bookings/{ready.Year}/{ready.Id}/decline", null);
        Assert.Equal(HttpStatusCode.NoContent, declined.StatusCode);
        var listed = await _client.GetFromJsonAsync<List<BookingDto>>("/api/bookings", Json) ?? [];
        Assert.DoesNotContain(listed, booking => booking.Id == ready.Id && booking.Status == "Incoming");
    }

    [Fact]
    public async Task Outside_request_becomes_an_Incoming_booking_on_the_unified_list()
    {
        var room = await CreateRoomAsync("501");
        var submit = await _client.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "in",
            Channel = "booking.com",
            From = "booking.com",
            To = "desk",
            Subject = "Request BDC-1",
            Kind = "booking-request",
            Status = "review",
            Body = JsonSerializer.Serialize(new
            {
                lastName = "Berg",
                firstName = "Ida",
                arrival = "2027-08-01",
                departure = "2027-08-03",
                roomId = room,
                guests = 1,
                externalReference = "BDC-1"
            })
        }, Json);
        Assert.Equal(HttpStatusCode.Created, submit.StatusCode);
        var message = await submit.Content.ReadFromJsonAsync<DispatchMessageDto>(Json);
        Assert.False(string.IsNullOrWhiteSpace(message!.BookingId));

        var incoming = await GetStayAsync(message.BookingId!);
        Assert.Equal("Incoming", incoming.Status);
        Assert.Equal("booking.com", incoming.Source);
        Assert.Equal("BDC-1", incoming.ExternalReference);
        Assert.True(incoming.ConfirmationNumber is > 0);

        var listed = await _client.GetFromJsonAsync<List<BookingDto>>("/api/bookings", Json) ?? [];
        Assert.Contains(listed, booking => booking.Id == incoming.Id && booking.Status == "Incoming");

        var accept = await _client.PostAsync($"/api/dispatch/{message.Id}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        var confirmed = await GetStayAsync(message.BookingId!);
        Assert.Equal("Confirmed", confirmed.Status);
        Assert.Equal(incoming.ConfirmationNumber, confirmed.ConfirmationNumber);
    }

    [Fact]
    public async Task Dispatch_accept_refuses_overlap_and_leaves_the_Incoming_booking()
    {
        var room = await CreateRoomAsync("601");
        var guest = await CreateGuestAsync("Haus");
        await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 9, 1), new DateOnly(2027, 9, 4));
        var submit = await _client.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "in",
            Channel = "email",
            Kind = "booking-request",
            Status = "review",
            Body = JsonSerializer.Serialize(new
            {
                lastName = "Quill",
                arrival = "2027-09-02",
                departure = "2027-09-05",
                roomId = room,
                guests = 1
            })
        }, Json);
        var message = await submit.Content.ReadFromJsonAsync<DispatchMessageDto>(Json);
        var incoming = await GetStayAsync(message!.BookingId!);
        Assert.Equal("Incoming", incoming.Status);
        Assert.Contains("Conflict", incoming.Notes);

        var accept = await _client.PostAsync($"/api/dispatch/{message.Id}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
        Assert.Equal("Incoming", (await GetStayAsync(message.BookingId!)).Status);
    }

    [Fact]
    public async Task Automation_confirms_complete_outside_Incoming_bookings_and_leaves_the_rest()
    {
        var room = await CreateRoomAsync("701");
        var other = await CreateRoomAsync("702");
        var guest = await CreateGuestAsync("Mara");
        await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 10, 1), new DateOnly(2027, 10, 4));

        await SubmitRequestAsync("Complete", other, "2027-10-10", "2027-10-12");
        await SubmitRequestAsync("Overlap", room, "2027-10-02", "2027-10-05");
        await _client.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "in",
            Channel = "email",
            Kind = "booking-request",
            Status = "review",
            Body = JsonSerializer.Serialize(new { lastName = "NoRoom", arrival = "2027-10-20", departure = "2027-10-22", guests = 1 })
        }, Json);

        var configResponse = await _client.GetAsync("/api/system/configuration");
        var config = configResponse.IsSuccessStatusCode
            ? await configResponse.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(Json) ?? new()
            : new System.Text.Json.Nodes.JsonObject();
        config["MessageAutomation"] = true;
        var saved = await _client.PutAsJsonAsync("/api/system/configuration", config, Json);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var processed = await _client.PostAsync("/api/dispatch/process", null);
        Assert.Equal(HttpStatusCode.OK, processed.StatusCode);
        var body = await processed.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal(1, body.GetProperty("processed").GetInt32());

        var listed = await _client.GetFromJsonAsync<List<BookingDto>>("/api/bookings", Json) ?? [];
        Assert.Contains(listed, booking => booking.Status == "Confirmed" && booking.Source == "email" && booking.RoomId == other);
        Assert.Contains(listed, booking => booking.Status == "Incoming" && booking.RoomId == room);
        Assert.Contains(listed, booking => booking.Status == "Incoming" && string.IsNullOrWhiteSpace(booking.RoomId));
    }

    [Fact]
    public async Task Import_keeps_overlapping_history_and_assigns_confirmation_numbers()
    {
        var root = Path.Combine(Path.GetTempPath(), "booking-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new FileKeyValueStore(root, NullLogger<FileKeyValueStore>.Instance);
            var bookings = new BookingService(store);
            var first = new BookingStorageModel
            {
                Year = 2026,
                ClientId = "g1",
                RoomId = "r1",
                ArrivalDate = new DateOnly(2026, 2, 1),
                DepartureDate = new DateOnly(2026, 2, 4),
                Status = "Confirmed",
                EntryTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            var second = new BookingStorageModel
            {
                Year = 2026,
                ClientId = "g2",
                RoomId = "r1",
                ArrivalDate = new DateOnly(2026, 2, 2),
                DepartureDate = new DateOnly(2026, 2, 5),
                Status = "Confirmed",
                EntryTime = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)
            };

            var (firstId, savedFirst) = await bookings.ImportAsync("2026_1", first);
            var (secondId, savedSecond) = await bookings.ImportAsync("2026_2", second);
            Assert.NotEqual(firstId, secondId);
            Assert.True(savedFirst.ConfirmationNumber is > 0);
            Assert.True(savedSecond.ConfirmationNumber is > 0);
            Assert.NotEqual(savedFirst.ConfirmationNumber, savedSecond.ConfirmationNumber);
            Assert.Equal(2, (await store.ListAsync<BookingStorageModel>("bookings")).Count);
            Assert.NotEmpty(await bookings.FindOverlapsAsync());

            var incoming = new BookingStorageModel
            {
                Year = 2026,
                ClientId = "g3",
                RoomId = "r1",
                ArrivalDate = new DateOnly(2026, 2, 3),
                DepartureDate = new DateOnly(2026, 2, 6),
                Status = "Incoming",
                GroupCode = "imported-party",
                EntryTime = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc)
            };
            await bookings.ImportAsync("2026_3", incoming);
            var (confirmed, error, status) = await bookings.ConfirmGroupAsync("imported-party");
            Assert.Equal(409, status);
            Assert.Equal(BookingService.OverlapError, error);
            Assert.Equal(0, confirmed);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task Check_in_and_cancel_keep_the_confirmation_number()
    {
        var room = await CreateRoomAsync("801");
        var guest = await CreateGuestAsync("Otto");
        var stay = await CreateStayAsync(guest, room, "Confirmed", new DateOnly(2027, 11, 1), new DateOnly(2027, 11, 3));
        var number = stay.ConfirmationNumber;
        var checkIn = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.Id}/check-in", new { ActualArrivalDate = "2027-11-01", ActualGuestCount = 1 }, Json);
        Assert.Equal(HttpStatusCode.OK, checkIn.StatusCode);
        var arrived = await checkIn.Content.ReadFromJsonAsync<BookingDto>(Json);
        Assert.Equal(number, arrived!.ConfirmationNumber);

        var cancel = await _client.PostAsync($"/api/bookings/{stay.Year}/{stay.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
    }

    private async Task SubmitRequestAsync(string lastName, string room, string arrival, string departure)
    {
        var submit = await _client.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "in",
            Channel = "email",
            Kind = "booking-request",
            Status = "review",
            Body = JsonSerializer.Serialize(new { lastName, arrival, departure, roomId = room, guests = 1 })
        }, Json);
        Assert.Equal(HttpStatusCode.Created, submit.StatusCode);
    }

    private async Task<string> CreateRoomAsync(string name)
    {
        var response = await _client.PostAsJsonAsync("/api/rooms", new { Name = name, Capacity = 2, HasBeds = "S" }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdRow>(Json))!.Id!;
    }

    private async Task<string> CreateGuestAsync(string lastName)
    {
        var response = await _client.PostAsJsonAsync("/api/clients", new { LastName = lastName }, Json);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IdRow>(Json))!.Id!;
    }

    private async Task<BookingDto> CreateStayAsync(string guest, string? room, string status, DateOnly arrival, DateOnly departure, string? groupCode = null)
    {
        var response = await PostStayAsync(guest, room, status, arrival, departure, groupCode);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingDto>(Json))!;
    }

    private Task<HttpResponseMessage> PostStayAsync(string guest, string? room, string status, DateOnly arrival, DateOnly departure, string? groupCode = null)
        => _client.PostAsJsonAsync("/api/bookings", new BookingDto(
            Year: arrival.Year,
            ClientId: guest,
            RoomId: room,
            Status: status,
            ArrivalDate: arrival,
            DepartureDate: departure,
            ExpectedGuestCount: 1,
            GroupCode: groupCode,
            Source: status == "Incoming" ? "desk" : "desk"), Json);

    private async Task<BookingDto> GetStayAsync(string id)
        => (await _client.GetFromJsonAsync<BookingDto>($"/api/bookings/by-id/{id}", Json))!;

    private sealed class IdRow
    {
        public string? Id { get; set; }
    }
}
