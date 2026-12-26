using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotelDruid.Mcp;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HotelDruid.Mcp.Tests;

[Collection("mcp")]
public sealed class ChannelMcpTests
{
    [Fact]
    public async Task Channel_tools_say_when_channel_management_is_off()
    {
        await using var hotel = await OpenAsync(channels: false);
        var tools = new ChannelTools(hotel.Client);

        var listed = await tools.ListChannels();
        Assert.False(listed.Ok);
        Assert.Contains("Channel management is off", listed.Summary);

        var read = await tools.ReadChannel("stand-in");
        Assert.False(read.Ok);
        Assert.Contains("Channel management is off", read.Summary);

        var bookings = await tools.ListChannelBookings();
        Assert.False(bookings.Ok);
        Assert.Contains("Channel management is off", bookings.Summary);

        var inbox = await tools.ListInbox();
        Assert.True(inbox.Ok, inbox.Summary);
    }

    [Fact]
    public async Task List_and_read_channels_include_approval_and_rate_plans()
    {
        await using var hotel = await OpenAsync(channels: true);
        var catalog = await SeedCatalogAsync(hotel);
        var tools = new ChannelTools(hotel.Client);

        var listed = await tools.ListChannels();
        Assert.True(listed.Ok, listed.Summary);
        var json = listed.Data!.ToJsonString();
        Assert.Contains("stand-in", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(catalog.OfferId, json);
        Assert.Contains("needsApproval", json);

        var read = await tools.ReadChannel("Stand-in");
        Assert.True(read.Ok, read.Summary);
        var channel = read.Data!["channel"]!;
        Assert.Equal("stand-in", channel["id"]!.GetValue<string>());
        Assert.True(channel["active"]!.GetValue<bool>());
        Assert.True(channel["needsApproval"]!.GetValue<bool>());
        Assert.Contains(catalog.OfferId, channel["offers"]!.ToJsonString());
        Assert.Contains(catalog.RoomTypeId, channel["roomTypes"]!.ToJsonString());
        Assert.Equal("none", channel["availability"]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Channel_bookings_filter_incoming_and_confirmed()
    {
        await using var hotel = await OpenAsync(channels: true);
        var catalog = await SeedCatalogAsync(hotel);
        var waiting = await hotel.Http.PostAsJsonAsync("/api/channels/reservations", new
        {
            lastName = "Rossi",
            arrival = "2027-06-01",
            departure = "2027-06-03",
            bookingReference = "SI-MCP-1",
            offerId = catalog.OfferId,
            kind = "reservation"
        });
        Assert.True(waiting.IsSuccessStatusCode, await waiting.Content.ReadAsStringAsync());
        var instant = await hotel.Http.PostAsJsonAsync("/api/channels/reservations", new
        {
            lastName = "Bianchi",
            arrival = "2027-06-10",
            departure = "2027-06-12",
            bookingReference = "SI-MCP-2",
            offerId = catalog.OfferId,
            kind = "reservation"
        });
        var instantBody = await instant.Content.ReadAsStringAsync();
        Assert.True(instant.IsSuccessStatusCode, instantBody);
        using var instantDoc = JsonDocument.Parse(instantBody);
        var bookingId = Text(instantDoc.RootElement, "BookingId");
        var stay = await hotel.Http.GetAsync($"/api/bookings/by-id/{bookingId}");
        var stayBody = await stay.Content.ReadAsStringAsync();
        Assert.True(stay.IsSuccessStatusCode, stayBody);
        using var stayDoc = JsonDocument.Parse(stayBody);
        var year = stayDoc.RootElement.TryGetProperty("Year", out var yearValue) ? yearValue.GetInt32() : 2027;
        var confirmedStay = await hotel.Http.PostAsync($"/api/bookings/{year}/{bookingId}/confirm", null);
        Assert.True(confirmedStay.IsSuccessStatusCode, await confirmedStay.Content.ReadAsStringAsync());

        var tools = new ChannelTools(hotel.Client);
        var incoming = await tools.ListChannelBookings("stand-in", "incoming");
        Assert.True(incoming.Ok, incoming.Summary);
        Assert.Contains("SI-MCP-1", incoming.Data!.ToJsonString());
        Assert.DoesNotContain("SI-MCP-2", incoming.Data.ToJsonString());

        var confirmed = await tools.ListChannelBookings("stand-in", "confirmed");
        Assert.True(confirmed.Ok, confirmed.Summary);
        Assert.Contains("SI-MCP-2", confirmed.Data!.ToJsonString());
        Assert.DoesNotContain("SI-MCP-1", confirmed.Data.ToJsonString());
        Assert.Contains("confirmationCode", confirmed.Data.ToJsonString());

        var all = await tools.ListChannelBookings("stand-in", "all");
        Assert.True(all.Ok, all.Summary);
        Assert.True(all.Data!["total"]!.GetValue<int>() >= 2);
    }

    [Fact]
    public async Task Inbox_confirm_decline_and_automation_use_the_shared_path()
    {
        await using var hotel = await OpenAsync(channels: false);
        var room = await CreateRoomAsync(hotel.Http, "801");
        var other = await CreateRoomAsync(hotel.Http, "802");
        var tools = new ChannelTools(hotel.Client);
        var admin = new AdminTools(hotel.Client);

        var complete = await tools.Submit("Complete", "2027-10-10", "2027-10-12", "801", "Ada");
        Assert.True(complete.Ok, complete.Summary);
        Assert.False(string.IsNullOrWhiteSpace(await CreateStayAsync(hotel.Http, other, "2027-10-01", "2027-10-04")));
        var overlap = await tools.Submit("Overlap", "2027-10-02", "2027-10-05", "802", "Nia");
        Assert.True(overlap.Ok, overlap.Summary);
        var incomplete = await hotel.Http.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "in",
            Channel = "email",
            Kind = "booking-request",
            Status = "review",
            Body = JsonSerializer.Serialize(new { lastName = "NoRoom", arrival = "2027-10-20", departure = "2027-10-22", guests = 1 })
        });
        Assert.True(incomplete.IsSuccessStatusCode, await incomplete.Content.ReadAsStringAsync());
        var extra = await tools.Submit("DeclineMe", "2027-12-01", "2027-12-03", "801", "Ugo");
        Assert.True(extra.Ok, extra.Summary);

        var waiting = await tools.ListInbox();
        Assert.True(waiting.Ok, waiting.Summary);
        Assert.True(waiting.Data!["total"]!.GetValue<int>() >= 4);
        var inboxJson = waiting.Data["bookings"]!.ToJsonString();
        Assert.Contains("email", inboxJson);
        Assert.Contains("confirmationCode", inboxJson);
        Assert.Contains("2027-10-10", inboxJson);
        Assert.Contains("2027-10-20", inboxJson);

        var toDecline = InboxId(waiting, "2027-12-01");
        var declined = await tools.DeclineInbox(toDecline);
        Assert.True(declined.Ok, declined.Summary);

        var afterDecline = await tools.ListInbox();
        Assert.DoesNotContain(toDecline, afterDecline.Data!.ToJsonString());

        var confirmed = await tools.ConfirmInbox(InboxId(afterDecline, "2027-10-10"));
        Assert.True(confirmed.Ok, confirmed.Summary);
        Assert.Equal("Confirmed", confirmed.Data!["booking"]!["status"]!.GetValue<string>());

        await tools.Submit("Later", "2027-11-01", "2027-11-03", "801", "Eva");
        await admin.Automation(true);
        var processed = await tools.Process();
        Assert.True(processed.Ok, processed.Summary);

        var leftover = await tools.ListInbox();
        Assert.True(leftover.Ok, leftover.Summary);
        var leftoverJson = leftover.Data!.ToJsonString();
        Assert.DoesNotContain("2027-11-01", leftoverJson);
        Assert.Contains("2027-10-02", leftoverJson);
        Assert.Contains("2027-10-20", leftoverJson);
        await admin.Automation(false);
        _ = room;
    }

    [Fact]
    public async Task Find_booking_by_confirmation_needs_the_code_and_both_dates()
    {
        await using var hotel = await OpenAsync(channels: false);
        var reservations = new ReservationTools(hotel.Client);
        var created = await reservations.Create("Adler", "Nora", room: "901", arrival: "2027-03-16", departure: "2027-03-18", guests: 1, source: "phone");
        Assert.True(created.Ok, created.Summary);
        var bookingId = created.Data!["booking"]!["id"]!.GetValue<string>();
        var stay = await hotel.Client.BookingAsync(bookingId, CancellationToken.None);
        var code = HotelClient.JsonText(stay!.Value, "ConfirmationCode");
        Assert.False(string.IsNullOrWhiteSpace(code));

        var tools = new ChannelTools(hotel.Client);
        var found = await tools.FindByConfirmation(code!, "2027-03-16", "2027-03-18");
        Assert.True(found.Ok, found.Summary);
        Assert.Equal(bookingId, found.Data!["booking"]!["id"]!.GetValue<string>());

        var wrongDates = await tools.FindByConfirmation(code!, "2027-03-17", "2027-03-18");
        Assert.False(wrongDates.Ok);

        var invalid = await tools.FindByConfirmation("000-000", "2027-03-16", "2027-03-18");
        Assert.False(invalid.Ok);
    }

    [Fact]
    public async Task Channel_reads_need_channels_read_on_the_pat()
    {
        await using var hotel = await OpenAsync(channels: true, pats: true);
        await SeedCatalogAsync(hotel);

        var denied = await CallWithPatAsync(hotel, ["mcp:read"], "list_channels", new Dictionary<string, object?>());
        Assert.False(denied.Ok, denied.Text);
        Assert.Equal(403, denied.Status);

        var allowed = await CallWithPatAsync(hotel, ["mcp:read", "channels:read"], "list_channels", new Dictionary<string, object?>());
        Assert.True(allowed.Ok, allowed.Text);
        Assert.Contains("stand-in", allowed.Text, StringComparison.OrdinalIgnoreCase);
    }

    private static string InboxId(HotelReply reply, string arrival)
    {
        foreach (var row in reply.Data!["bookings"]!.AsArray())
        {
            if (row?["arrival"]?.GetValue<string>() == arrival)
                return row["id"]!.GetValue<string>();
        }

        throw new InvalidOperationException("No Incoming booking arrived on " + arrival + ": " + reply.Data.ToJsonString());
    }

    private static async Task<(bool Ok, int? Status, string Text)> CallWithPatAsync(
        IsolatedHotel hotel,
        string[] scopes,
        string tool,
        Dictionary<string, object?> arguments)
    {
        var created = await hotel.Http.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "mcp-channel",
            scopes,
            expiresAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var pat = doc.RootElement.TryGetProperty("Token", out var token) || doc.RootElement.TryGetProperty("token", out token)
            ? token.GetString()!
            : throw new InvalidOperationException(body);

        var toolHttp = hotel.Factory.CreateClient();
        var mcpHttp = hotel.Factory.CreateClient();
        mcpHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pat);
        hotel.Factory.Services.GetRequiredService<HotelHttpSlot>().Override = toolHttp;
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(mcpHttp.BaseAddress!, "mcp"),
                Name = "hoteldruid-channel-pat"
            },
            mcpHttp,
            LoggerFactory.Create(_ => { }),
            ownsHttpClient: false);
        await using var mcp = await McpClient.CreateAsync(transport);
        var result = await mcp.CallToolAsync(tool, arguments);
        return ReadToolStatus(result);
    }

    private static (bool Ok, int? Status, string Text) ReadToolStatus(CallToolResult result)
    {
        var text = result.StructuredContent is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } structured
            ? structured.GetRawText()
            : string.Join('\n', result.Content.Select(block => block.ToString()));
        if (result.StructuredContent is not { ValueKind: JsonValueKind.Object } reply)
            return (result.IsError != true, null, text);

        var ok = ReadBool(reply, "ok") ?? ReadBool(reply, "Ok") ?? result.IsError != true;
        int? status = null;
        if ((reply.TryGetProperty("data", out var data) || reply.TryGetProperty("Data", out data))
            && data.ValueKind == JsonValueKind.Object
            && (data.TryGetProperty("status", out var statusNode) || data.TryGetProperty("Status", out statusNode))
            && statusNode.TryGetInt32(out var code))
        {
            status = code;
        }

        return (ok && result.IsError != true, status, text);
    }

    private static bool? ReadBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static async Task<IsolatedHotel> OpenAsync(bool channels, bool pats = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "hoteldruid-mcp-channel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previous = Environment.GetEnvironmentVariable("HOTELDRUID_DATAROOT");
        Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var http = factory.CreateClient();
        await SaveConfigAsync(http, channels, pats);
        await http.PostAsJsonAsync("/api/rooms", new { Name = "901", Capacity = 2, HasBeds = "S" });
        return new IsolatedHotel(factory, http, new HotelClient(http), root, previous);
    }

    private static async Task SaveConfigAsync(HttpClient client, bool channels, bool pats)
    {
        SystemConfiguration? existing = null;
        var current = await client.GetAsync("/api/system/configuration");
        if (current.IsSuccessStatusCode)
            existing = await current.Content.ReadFromJsonAsync<SystemConfiguration>();
        existing ??= new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 };
        existing.ChannelManagementAllowed = channels;
        existing.PersonalAccessTokensAllowed = pats;
        var saved = await client.PutAsJsonAsync("/api/system/configuration", existing);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    private static async Task<(string OfferId, string RoomTypeId)> SeedCatalogAsync(IsolatedHotel hotel)
    {
        var room1 = await CreateRoomAsync(hotel.Http, "701");
        var room2 = await CreateRoomAsync(hotel.Http, "702");
        var tariff = await CreateTariffAsync(hotel.Http, "Rack 701");
        await AssignAsync(hotel.Http, tariff, room1);
        await AssignAsync(hotel.Http, tariff, room2);
        var typeId = await CreateTypeAsync(hotel.Http, "Double 701", room1, room2);
        var offerId = await CreateOfferAsync(hotel.Http, "Rack 701", typeId, tariff);
        var saved = await hotel.Http.PostAsJsonAsync("/api/channels/sets", new
        {
            name = "Stand-in rack",
            channelId = "stand-in",
            offerIds = new[] { offerId },
            enabled = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        return (offerId, typeId);
    }

    private static async Task<string> CreateRoomAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/rooms", new { name, capacity = 2 });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task<string> CreateTariffAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/tariffs", new
        {
            name,
            applicabilityMode = "AnyDay",
            pricePerNight = 80,
            priority = 1,
            isActive = true,
            targetType = "Room",
            rateUnit = "Daily"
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
        var response = await client.PostAsJsonAsync("/api/channels/offers", new { name, roomTypeId, tariffId, enabled = true });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return Text(doc.RootElement, "Id")!;
    }

    private static async Task<string> CreateStayAsync(HttpClient client, string roomId, string arrival, string departure)
    {
        var guestResponse = await client.PostAsJsonAsync("/api/clients", new { lastName = "Taken" });
        Assert.True(guestResponse.IsSuccessStatusCode, await guestResponse.Content.ReadAsStringAsync());
        using var guestDoc = JsonDocument.Parse(await guestResponse.Content.ReadAsStringAsync());
        var guestId = Text(guestDoc.RootElement, "Id");
        var created = await client.PostAsJsonAsync("/api/bookings", new
        {
            year = 2027,
            clientId = guestId,
            roomId,
            status = "Confirmed",
            arrivalDate = arrival,
            departureDate = departure,
            expectedGuestCount = 1,
            source = "desk"
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        using var bookingDoc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return Text(bookingDoc.RootElement, "Id")!;
    }

    private static string? Text(JsonElement element, string pascal)
    {
        if (element.TryGetProperty(pascal, out var value) || element.TryGetProperty(char.ToLowerInvariant(pascal[0]) + pascal[1..], out value))
            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return null;
    }

    private sealed class IsolatedHotel(WebApplicationFactory<Program> factory, HttpClient http, HotelClient client, string root, string? previousRoot) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public HttpClient Http { get; } = http;
        public HotelClient Client { get; } = client;

        public ValueTask DisposeAsync()
        {
            Http.Dispose();
            Factory.Dispose();
            Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", previousRoot);
            try { Directory.Delete(root, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }
}
