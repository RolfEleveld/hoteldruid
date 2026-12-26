using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;

namespace HotelDruid.Mcp;

[McpServerToolType]
public sealed class ChannelTools(HotelClient hotel)
{
    [McpServerTool(Name = "submit_channel_request", Title = "Submit an outside booking request", ReadOnly = false, Idempotent = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Place an OTA or partner-hotel request on the inbox. The hotel stores it as an Incoming booking on Received. Confirm it with confirm_channel_request. The hotel stores no channel password.")]
    public Task<HotelReply> Submit(
        [Description("Surname on the outside booking.")] string lastName,
        [Description("Arrival yyyy-MM-dd.")] string arrival,
        [Description("Departure yyyy-MM-dd.")] string departure,
        [Description("Room name or room id they asked for.")] string room,
        [Description("Given name.")] string? firstName = null,
        [Description("Guest email. The confirmation is addressed here.")] string? email = null,
        [Description("People on the request. Default 1.")] int guests = 1,
        [Description("Channel: email, booking.com, or the partner hotel's name. Default email.")] string? channel = null,
        [Description("Who sent it. Default is the channel.")] string? from = null,
        [Description("Their booking number. Stored on the message. confirm writes the message id onto the stay as the external reference.")] string? externalReference = null,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => SubmitCore(lastName, arrival, departure, room, firstName, email, guests, channel, from, externalReference, cancellationToken));

    [McpServerTool(Name = "list_messages", Title = "List messages", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("List the batch inbox and outbox. Direction is in or out. Status for an inbox request is often review or confirmed. Status for an outgoing row is ready, then relayed. The hotel does not send these.")]
    public Task<HotelReply> List(
        [Description("in or out. Omit for both.")] string? direction = null,
        [Description("Status filter, such as ready or confirmed.")] string? status = null,
        [Description("How many rows to return. Default 20.")] int limit = 20,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => ListCore(direction, status, limit, cancellationToken));

    [McpServerTool(Name = "confirm_channel_request", Title = "Confirm an outside booking", ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Confirm the Incoming booking linked to one inbox request. The request must already carry a surname, dates, and a room. A confirmation is queued on the outbox. The hotel still does not send it.")]
    public Task<HotelReply> Confirm(
        [Description("Inbox message id from submit_channel_request or list_messages.")] string messageId,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(async () =>
        {
            var message = await hotel.PostAsync($"api/dispatch/{Uri.EscapeDataString(messageId)}/accept", new { }, cancellationToken);
            if (message is null)
                return new HotelReply(false, "The request was not found.", null, "list_messages direction in.");
            var bookingId = HotelClient.JsonText(message.Value, "BookingId");
            return new HotelReply(true, bookingId is null ? "The request was not turned into a booking." : $"Confirmed as booking {bookingId}. A confirmation is waiting on the outbox.", new JsonObject { ["message"] = Project(message.Value) }, "read_booking for the new stay. mark_message_relayed only after a tool has actually sent the confirmation.");
        });

    [McpServerTool(Name = "process_channel_inbox", Title = "Process the Received inbox", ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Run the unified inbox pass on Received. Complete Incoming bookings from outside requests are confirmed only when automation is on. Incomplete stays, and stays that would overlap, stay on Received. This tool does not turn automation on.")]
    public Task<HotelReply> Process(CancellationToken cancellationToken = default)
        => HotelCall.Run(async () =>
        {
            var result = await hotel.PostAsync("api/dispatch/process", new { }, cancellationToken);
            var processed = result is null ? 0 : HotelClient.JsonInt(result.Value, "processed");
            if (processed == 0 && result is not null && result.Value.TryGetProperty("Processed", out var pascal) && pascal.TryGetInt32(out var named))
                processed = named;
            return new HotelReply(true, processed == 0
                ? "The inbox pass finished. Nothing was confirmed. Automation may be off, or the waiting stays are incomplete or overlapping."
                : $"The inbox pass confirmed {processed} Incoming booking(s).", result is null ? null : JsonNode.Parse(result.Value.GetRawText()), "list_inbox to see what is still waiting on Received.");
        });

    [McpServerTool(Name = "list_channels", Title = "List channels", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("List the hotel channels when channel management is on: whether each is active, whether it needs approval, and the Daily rate plans it may sell. When channel management is off, this tool says so.")]
    public Task<HotelReply> ListChannels(CancellationToken cancellationToken = default)
        => HotelCall.Run(() => ListChannelsCore(cancellationToken));

    [McpServerTool(Name = "read_channel", Title = "Read a channel", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read one channel: room types, rate offers, and the last availability snapshot time and status. Pass the channel id or name. When channel management is off, this tool says so.")]
    public Task<HotelReply> ReadChannel(
        [Description("Channel id or channel name.")] string channel,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => ReadChannelCore(channel, cancellationToken));

    [McpServerTool(Name = "list_channel_bookings", Title = "List channel bookings", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("List bookings that arrived from a channel. Filter by incoming or confirmed, or omit the filter for all. Each row has the booking reference, dates, and confirmation code. When channel management is off, this tool says so.")]
    public Task<HotelReply> ListChannelBookings(
        [Description("Channel id or name. Omit for every channel.")] string? channel = null,
        [Description("incoming, confirmed, or all. Default all.")] string? status = null,
        [Description("How many rows to return. Default 20.")] int limit = 20,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => ListChannelBookingsCore(channel, status, limit, cancellationToken));

    [McpServerTool(Name = "list_inbox", Title = "List Received", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("List the unified waiting list on Received: Incoming bookings with source, their reference, dates, and the confirmation code when the hotel has assigned one.")]
    public Task<HotelReply> ListInbox(
        [Description("How many rows to return. Default 20.")] int limit = 20,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => ListInboxCore(limit, cancellationToken));

    [McpServerTool(Name = "confirm_inbox_booking", Title = "Confirm an Incoming booking", ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Confirm one Incoming booking on Received through the shared booking path. The stay needs a room, and the room must be free. Incomplete or overlapping stays stay on Received.")]
    public Task<HotelReply> ConfirmInbox(
        [Description("Booking id from list_inbox.")] string bookingId,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => ConfirmInboxCore(bookingId, cancellationToken));

    [McpServerTool(Name = "decline_inbox_booking", Title = "Decline an Incoming booking", ReadOnly = false, Idempotent = true, Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Decline one Incoming booking on Received. Use this only when the person asked to decline that stay.")]
    public Task<HotelReply> DeclineInbox(
        [Description("Booking id from list_inbox.")] string bookingId,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => DeclineInboxCore(bookingId, cancellationToken));

    [McpServerTool(Name = "find_booking_by_confirmation", Title = "Find a booking by confirmation code", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Find a stay by its Base58 confirmation code XXX-XXX and the arrival and departure dates. The code alone is not enough. Wrong dates or an invalid code find nothing.")]
    public Task<HotelReply> FindByConfirmation(
        [Description("Confirmation code, such as A2B-C3D.")] string code,
        [Description("Arrival yyyy-MM-dd.")] string arrival,
        [Description("Departure yyyy-MM-dd.")] string departure,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => FindByConfirmationCore(code, arrival, departure, cancellationToken));

    [McpServerTool(Name = "queue_message", Title = "Queue a message", ReadOnly = false, Idempotent = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Put an email, WhatsApp, SMS, or post row on the outbox. Email is inline: do not attach the invoice. The hotel stores the row and does not send it. Use issue_document when the row should be a rendered invoice or confirmation.")]
    public Task<HotelReply> Queue(
        [Description("Who receives it.")] string to,
        [Description("Subject line.")] string subject,
        [Description("Inline body.")] string body,
        [Description("email, whatsapp, sms, or post. Default email.")] string? channel = null,
        [Description("Sender address or desk name.")] string? from = null,
        [Description("Booking id this message belongs to.")] string? bookingId = null,
        [Description("confirmation, invoice, or a short kind.")] string? kind = null,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(() => QueueCore(to, subject, body, channel, from, bookingId, kind, cancellationToken));

    [McpServerTool(Name = "mark_message_relayed", Title = "Mark a message relayed", ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Write the moment an integration tool actually handed the message to the channel. Call this only after the send has happened. The hotel itself does not send.")]
    public Task<HotelReply> Relay(
        [Description("Message id.")] string messageId,
        [Description("Relay time in ISO-8601. Omit for now.")] string? relayedAt = null,
        CancellationToken cancellationToken = default)
        => HotelCall.Run(async () =>
        {
            DateTime? when = null;
            if (!string.IsNullOrWhiteSpace(relayedAt))
            {
                if (!DateTime.TryParse(relayedAt, out var parsed))
                    return new HotelReply(false, "relayedAt must be a date and time.", null, "Omit it to use the current time.");
                when = parsed.ToUniversalTime();
            }

            var updated = await hotel.PostAsync($"api/dispatch/{Uri.EscapeDataString(messageId)}/relayed", new { RelayedAt = when }, cancellationToken);
            return new HotelReply(true, "The message is marked relayed.", updated is null ? null : new JsonObject { ["message"] = Project(updated.Value) }, "list_messages status ready for anything still waiting.");
        });

    private async Task<HotelReply> SubmitCore(string lastName, string arrival, string departure, string room, string? firstName, string? email, int guests, string? channel, string? from, string? externalReference, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(lastName))
            return new HotelReply(false, "A surname is required.", null, "Ask for the guest surname on the outside booking.");
        if (HotelClient.Date(arrival) is null || HotelClient.Date(departure) is null)
            return new HotelReply(false, "Arrival and departure must be yyyy-MM-dd.", null, "Ask for both dates.");
        var resolved = await hotel.RoomAsync(room, cancellationToken);
        if (resolved is null)
            return new HotelReply(false, $"Room {room} is not in the hotel.", null, "find_availability, then submit again with a room that exists.");

        var payload = new JsonObject
        {
            ["lastName"] = lastName.Trim(),
            ["firstName"] = string.IsNullOrWhiteSpace(firstName) ? null : firstName.Trim(),
            ["email"] = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            ["arrival"] = arrival,
            ["departure"] = departure,
            ["roomId"] = resolved.Value.Id,
            ["guests"] = guests < 1 ? 1 : guests,
            ["externalReference"] = string.IsNullOrWhiteSpace(externalReference) ? null : externalReference.Trim()
        };
        var name = string.IsNullOrWhiteSpace(channel) ? "email" : channel.Trim();
        var created = await hotel.PostAsync("api/dispatch", new
        {
            Direction = "in",
            Channel = name,
            From = string.IsNullOrWhiteSpace(from) ? name : from.Trim(),
            To = "desk",
            Subject = string.IsNullOrWhiteSpace(externalReference) ? $"Request for {resolved.Value.Name}" : $"Request {externalReference.Trim()}",
            Body = payload.ToJsonString(),
            Kind = "booking-request",
            Status = "review"
        }, cancellationToken);
        if (created is null)
            return new HotelReply(false, "The request was not stored.", null, "list_messages direction in.");
        return new HotelReply(true, $"Request stored for {lastName.Trim()}, room {resolved.Value.Name}. It is waiting on Received until it is confirmed.", new JsonObject
        {
            ["message"] = Project(created.Value),
            ["room"] = resolved.Value.Name,
            ["externalReferenceOnSubject"] = string.IsNullOrWhiteSpace(externalReference) ? null : externalReference.Trim()
        }, "confirm_channel_request with this message id. After confirm, write their number with change_reservation if it is not already the message id.");
    }

    private async Task<HotelReply> ListCore(string? direction, string? status, int limit, CancellationToken cancellationToken)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(direction))
            query.Add("direction=" + Uri.EscapeDataString(direction.Trim()));
        if (!string.IsNullOrWhiteSpace(status))
            query.Add("status=" + Uri.EscapeDataString(status.Trim()));
        var path = "api/dispatch" + (query.Count == 0 ? "" : "?" + string.Join('&', query));
        var rows = new JsonArray();
        var count = 0;
        foreach (var message in await hotel.ArrayAsync(path, cancellationToken))
        {
            count++;
            if (rows.Count >= Math.Clamp(limit, 1, 50))
                continue;
            rows.Add(Project(message));
        }

        return new HotelReply(true, $"{count} message(s).", new JsonObject { ["total"] = count, ["messages"] = rows }, "confirm_channel_request for an inbox request. mark_message_relayed after a real send.");
    }

    private async Task<HotelReply> QueueCore(string to, string subject, string body, string? channel, string? from, string? bookingId, string? kind, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(to) || string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body))
            return new HotelReply(false, "To, subject, and body are required.", null, "Write the message inline.");
        int? year = null;
        if (!string.IsNullOrWhiteSpace(bookingId))
        {
            var booking = await hotel.BookingAsync(bookingId, cancellationToken);
            if (booking is null)
                return new HotelReply(false, "That booking was not found.", null, "search_hotel, or omit bookingId.");
            year = HotelClient.JsonInt(booking.Value, "Year");
            bookingId = HotelClient.JsonText(booking.Value, "Id");
        }

        var name = string.IsNullOrWhiteSpace(channel) ? "email" : channel.Trim();
        var created = await hotel.PostAsync("api/dispatch", new
        {
            Direction = "out",
            Channel = name,
            To = to.Trim(),
            From = string.IsNullOrWhiteSpace(from) ? "desk" : from.Trim(),
            Subject = subject.Trim(),
            Body = body,
            BookingId = bookingId,
            Year = year,
            Kind = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim(),
            Status = "ready"
        }, cancellationToken);
        return new HotelReply(true, "The message is ready for a relay tool. The hotel did not send it.", created is null ? null : new JsonObject { ["message"] = Project(created.Value) }, "mark_message_relayed after the tool sends it.");
    }

    private async Task<HotelReply> ListChannelsCore(CancellationToken cancellationToken)
    {
        var gate = await ChannelGateAsync(cancellationToken);
        if (gate is not null)
            return gate;

        var channels = await hotel.ArrayAsync("api/channels", cancellationToken);
        var sets = await hotel.ArrayAsync("api/channels/sets", cancellationToken);
        var offers = await hotel.ArrayAsync("api/channels/offers", cancellationToken);
        var rows = new JsonArray();
        foreach (var channel in channels)
            rows.Add(ProjectChannel(channel, sets, offers));
        return new HotelReply(true, $"{rows.Count} channel(s).", new JsonObject { ["channels"] = rows }, "read_channel for one channel, or list_channel_bookings.");
    }

    private async Task<HotelReply> ReadChannelCore(string channel, CancellationToken cancellationToken)
    {
        var gate = await ChannelGateAsync(cancellationToken);
        if (gate is not null)
            return gate;
        if (string.IsNullOrWhiteSpace(channel))
            return new HotelReply(false, "A channel id or name is required.", null, "list_channels.");

        var channels = await hotel.ArrayAsync("api/channels", cancellationToken);
        JsonElement? match = null;
        foreach (var row in channels)
        {
            if (Same(HotelClient.JsonText(row, "Id"), channel) || Same(HotelClient.JsonText(row, "Name"), channel))
            {
                match = row;
                break;
            }
        }

        if (match is null)
            return new HotelReply(false, $"Channel {channel.Trim()} was not found.", null, "list_channels.");

        var id = HotelClient.JsonText(match.Value, "Id") ?? channel.Trim();
        var sets = await hotel.ArrayAsync("api/channels/sets", cancellationToken);
        var offers = await hotel.ArrayAsync("api/channels/offers", cancellationToken);
        var roomTypes = await hotel.ArrayAsync("api/channels/room-types", cancellationToken);
        var snapshots = await hotel.ArrayAsync("api/channels/availability/snapshots", cancellationToken);
        var allowed = AllowedOffers(id, sets, offers);
        var types = new JsonArray();
        var seenTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var offer in allowed)
        {
            var typeId = offer?["roomTypeId"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(typeId) || !seenTypes.Add(typeId))
                continue;
            foreach (var roomType in roomTypes)
            {
                if (!Same(HotelClient.JsonText(roomType, "Id"), typeId))
                    continue;
                types.Add(new JsonObject
                {
                    ["id"] = HotelClient.JsonText(roomType, "Id"),
                    ["name"] = HotelClient.JsonText(roomType, "Name"),
                    ["maxGuests"] = HotelClient.JsonInt(roomType, "MaxGuests"),
                    ["enabled"] = HotelClient.JsonBool(roomType, "Enabled")
                });
            }
        }

        JsonObject? snapshot = null;
        foreach (var row in snapshots)
        {
            if (!Same(HotelClient.JsonText(row, "ChannelId"), id))
                continue;
            snapshot = new JsonObject
            {
                ["channelId"] = HotelClient.JsonText(row, "ChannelId"),
                ["from"] = HotelClient.JsonText(row, "From"),
                ["to"] = HotelClient.JsonText(row, "To"),
                ["computedAt"] = HotelClient.JsonRaw(row, "ComputedAt"),
                ["status"] = "written"
            };
            break;
        }

        snapshot ??= new JsonObject { ["status"] = "none" };
        var projected = ProjectChannel(match.Value, sets, offers);
        projected["roomTypes"] = types;
        projected["offers"] = allowed;
        projected["availability"] = snapshot;
        return new HotelReply(true, $"Channel {HotelClient.JsonText(match.Value, "Name") ?? id}.", new JsonObject { ["channel"] = projected }, "list_channel_bookings for stays from this channel.");
    }

    private async Task<HotelReply> ListChannelBookingsCore(string? channel, string? status, int limit, CancellationToken cancellationToken)
    {
        var gate = await ChannelGateAsync(cancellationToken);
        if (gate is not null)
            return gate;

        var filter = string.IsNullOrWhiteSpace(status) ? "all" : status.Trim().ToLowerInvariant();
        if (filter is not ("all" or "incoming" or "confirmed"))
            return new HotelReply(false, "Status must be incoming, confirmed, or all.", null, "Omit status for every channel booking.");

        string? channelId = null;
        if (!string.IsNullOrWhiteSpace(channel))
        {
            foreach (var row in await hotel.ArrayAsync("api/channels", cancellationToken))
            {
                if (Same(HotelClient.JsonText(row, "Id"), channel) || Same(HotelClient.JsonText(row, "Name"), channel))
                {
                    channelId = HotelClient.JsonText(row, "Id");
                    break;
                }
            }

            if (channelId is null)
                return new HotelReply(false, $"Channel {channel.Trim()} was not found.", null, "list_channels.");
        }

        var rows = new JsonArray();
        var total = 0;
        foreach (var delivery in await hotel.ArrayAsync("api/channels/reservations", cancellationToken))
        {
            if (channelId is not null && !Same(HotelClient.JsonText(delivery, "ChannelId"), channelId))
                continue;

            var bookingId = HotelClient.JsonText(delivery, "BookingId");
            JsonElement? booking = null;
            if (!string.IsNullOrWhiteSpace(bookingId))
            {
                try
                {
                    booking = await hotel.BookingAsync(bookingId, cancellationToken);
                }
                catch (HotelCallException)
                {
                    booking = null;
                }
            }

            var bookingStatus = booking is null ? null : HotelClient.JsonText(booking.Value, "Status");
            var deliveryStatus = HotelClient.JsonText(delivery, "Status");
            var incoming = booking is not null ? IsIncomingStatus(bookingStatus) : IsIncomingDelivery(deliveryStatus);
            var confirmed = booking is not null
                ? string.Equals(bookingStatus, "Confirmed", StringComparison.OrdinalIgnoreCase)
                : string.Equals(deliveryStatus, "confirmed", StringComparison.OrdinalIgnoreCase);
            if (filter == "incoming" && !incoming)
                continue;
            if (filter == "confirmed" && !confirmed)
                continue;

            total++;
            if (rows.Count >= Math.Clamp(limit, 1, 50))
                continue;
            rows.Add(new JsonObject
            {
                ["channelId"] = HotelClient.JsonText(delivery, "ChannelId"),
                ["bookingId"] = bookingId,
                ["bookingReference"] = HotelClient.JsonText(delivery, "BookingReference"),
                ["arrival"] = HotelClient.JsonText(delivery, "Arrival") ?? (booking is null ? null : HotelClient.JsonText(booking.Value, "ArrivalDate")),
                ["departure"] = HotelClient.JsonText(delivery, "Departure") ?? (booking is null ? null : HotelClient.JsonText(booking.Value, "DepartureDate")),
                ["confirmationCode"] = (booking is null ? null : HotelClient.JsonText(booking.Value, "ConfirmationCode")) ?? HotelClient.JsonText(delivery, "ConfirmationCode"),
                ["status"] = bookingStatus ?? deliveryStatus,
                ["deliveryStatus"] = deliveryStatus,
                ["roomId"] = (booking is null ? null : HotelClient.JsonText(booking.Value, "RoomId")) ?? HotelClient.JsonText(delivery, "RoomId")
            });
        }

        return new HotelReply(true, $"{total} channel booking(s).", new JsonObject { ["total"] = total, ["bookings"] = rows }, "read_booking, or list_inbox for stays still waiting.");
    }

    private async Task<HotelReply> ListInboxCore(int limit, CancellationToken cancellationToken)
    {
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        var waiting = new List<JsonObject>();
        foreach (var booking in await hotel.ArrayAsync("api/bookings", cancellationToken))
        {
            if (!IsIncomingStatus(HotelClient.JsonText(booking, "Status")))
                continue;
            var roomId = HotelClient.JsonText(booking, "RoomId");
            waiting.Add(new JsonObject
            {
                ["id"] = HotelClient.JsonText(booking, "Id"),
                ["year"] = HotelClient.JsonInt(booking, "Year"),
                ["source"] = HotelClient.JsonText(booking, "Source"),
                ["reference"] = HotelClient.JsonText(booking, "ExternalReference"),
                ["arrival"] = HotelClient.JsonText(booking, "ArrivalDate"),
                ["departure"] = HotelClient.JsonText(booking, "DepartureDate"),
                ["confirmationCode"] = HotelClient.JsonText(booking, "ConfirmationCode"),
                ["room"] = roomId is not null && names.TryGetValue(roomId, out var name) ? name : roomId,
                ["roomId"] = roomId
            });
        }

        waiting.Sort((left, right) => string.Compare(left["arrival"]?.GetValue<string>(), right["arrival"]?.GetValue<string>(), StringComparison.Ordinal));
        var rows = BookingView.Take(waiting, Math.Clamp(limit, 1, 50), out var total);
        return new HotelReply(true, $"{total} Incoming booking(s) on Received.", new JsonObject { ["total"] = total, ["bookings"] = rows }, "confirm_inbox_booking or decline_inbox_booking for one stay.");
    }

    private async Task<HotelReply> ConfirmInboxCore(string bookingId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            return new HotelReply(false, "A booking id is required.", null, "list_inbox.");
        var booking = await hotel.BookingAsync(bookingId, cancellationToken);
        if (booking is null)
            return new HotelReply(false, "That booking was not found.", null, "list_inbox.");
        if (!IsIncomingStatus(HotelClient.JsonText(booking.Value, "Status")))
            return new HotelReply(false, "Only an Incoming booking can be confirmed.", null, "read_booking for the current status.");

        var year = HotelClient.JsonInt(booking.Value, "Year");
        var id = HotelClient.JsonText(booking.Value, "Id") ?? bookingId.Trim();
        var confirmed = await hotel.PostAsync($"api/bookings/{year}/{Uri.EscapeDataString(id)}/confirm", new { }, cancellationToken);
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        var roomId = confirmed is null ? HotelClient.JsonText(booking.Value, "RoomId") : HotelClient.JsonText(confirmed.Value, "RoomId");
        var room = roomId is not null && names.TryGetValue(roomId, out var name) ? name : roomId;
        return new HotelReply(true, $"Confirmed booking {id}.", confirmed is null ? null : new JsonObject { ["booking"] = BookingView.Brief(confirmed.Value, null, room) }, "read_booking for the stay.");
    }

    private async Task<HotelReply> DeclineInboxCore(string bookingId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            return new HotelReply(false, "A booking id is required.", null, "list_inbox.");
        var booking = await hotel.BookingAsync(bookingId, cancellationToken);
        if (booking is null)
            return new HotelReply(false, "That booking was not found.", null, "list_inbox.");
        if (!IsIncomingStatus(HotelClient.JsonText(booking.Value, "Status")))
            return new HotelReply(false, "Only an Incoming booking can be declined.", null, "read_booking for the current status.");

        var year = HotelClient.JsonInt(booking.Value, "Year");
        var id = HotelClient.JsonText(booking.Value, "Id") ?? bookingId.Trim();
        await hotel.PostAsync($"api/bookings/{year}/{Uri.EscapeDataString(id)}/decline", new { }, cancellationToken);
        return new HotelReply(true, $"Declined booking {id}.", new JsonObject { ["bookingId"] = id, ["year"] = year }, "list_inbox for what is still waiting.");
    }

    private async Task<HotelReply> FindByConfirmationCore(string code, string arrival, string departure, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
            return new HotelReply(false, "A confirmation code is required.", null, "Ask for the XXX-XXX code.");
        if (HotelClient.Date(arrival) is not DateOnly from || HotelClient.Date(departure) is not DateOnly to)
            return new HotelReply(false, "Arrival and departure must be yyyy-MM-dd.", null, "Ask for both dates.");

        JsonElement? found;
        try
        {
            found = await hotel.GetAsync($"api/bookings/lookup?code={Uri.EscapeDataString(code.Trim())}&arrival={BookingView.Day(from)}&departure={BookingView.Day(to)}", cancellationToken);
        }
        catch (HotelCallException ex) when (ex.Status is 400 or 404)
        {
            return new HotelReply(false, ex.Message, new JsonObject { ["status"] = ex.Status }, "Check the confirmation code and both dates.");
        }

        if (found is null)
            return new HotelReply(false, "No booking matches that confirmation code and those dates.", null, "Check the confirmation code and both dates.");

        var booking = found.Value.TryGetProperty("Booking", out var nested) ? nested : found.Value;
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        var roomId = HotelClient.JsonText(booking, "RoomId");
        var room = roomId is not null && names.TryGetValue(roomId, out var name) ? name : roomId;
        var printed = HotelClient.JsonText(found.Value, "Code") ?? HotelClient.JsonText(booking, "ConfirmationCode");
        return new HotelReply(true, $"Booking {HotelClient.JsonText(booking, "Id")} matches {printed}.", new JsonObject
        {
            ["code"] = printed,
            ["booking"] = BookingView.Brief(booking, null, room)
        }, "read_booking for the stay.");
    }

    private async Task<HotelReply?> ChannelGateAsync(CancellationToken cancellationToken)
    {
        var status = await hotel.GetAsync("api/channels/status", cancellationToken);
        if (status is not null && HotelClient.JsonBool(status.Value, "Allowed"))
            return null;
        return new HotelReply(false, "Channel management is off.", new JsonObject { ["allowed"] = false }, "Turn on Allow channel management on Setup. list_inbox still works for Received.");
    }

    private static JsonObject ProjectChannel(JsonElement channel, IReadOnlyList<JsonElement> sets, IReadOnlyList<JsonElement> offers)
    {
        var id = HotelClient.JsonText(channel, "Id");
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = HotelClient.JsonText(channel, "Name"),
            ["connector"] = HotelClient.JsonText(channel, "Connector"),
            ["active"] = HotelClient.JsonBool(channel, "Enabled"),
            ["needsApproval"] = HotelClient.JsonBool(channel, "NeedsApproval"),
            ["allowedRatePlans"] = AllowedOffers(id, sets, offers)
        };
    }

    private static JsonArray AllowedOffers(string? channelId, IReadOnlyList<JsonElement> sets, IReadOnlyList<JsonElement> offers)
    {
        var allowed = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in sets)
        {
            if (!Same(HotelClient.JsonText(set, "ChannelId"), channelId))
                continue;
            if (!set.TryGetProperty("OfferIds", out var ids) || ids.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var offerId in ids.EnumerateArray())
            {
                var id = offerId.ValueKind == JsonValueKind.String ? offerId.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    continue;
                foreach (var offer in offers)
                {
                    if (!Same(HotelClient.JsonText(offer, "Id"), id))
                        continue;
                    allowed.Add(new JsonObject
                    {
                        ["id"] = HotelClient.JsonText(offer, "Id"),
                        ["name"] = HotelClient.JsonText(offer, "Name"),
                        ["roomTypeId"] = HotelClient.JsonText(offer, "RoomTypeId"),
                        ["tariffId"] = HotelClient.JsonText(offer, "TariffId"),
                        ["enabled"] = HotelClient.JsonBool(offer, "Enabled")
                    });
                }
            }
        }

        return allowed;
    }

    private static bool Same(string? left, string? right)
        => !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right)
           && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool IsIncomingStatus(string? status)
        => string.IsNullOrWhiteSpace(status) || status.Equals("Incoming", StringComparison.OrdinalIgnoreCase);

    private static bool IsIncomingDelivery(string? status)
        => status is null
           || status.Equals("waiting", StringComparison.OrdinalIgnoreCase)
           || status.Equals("conflict", StringComparison.OrdinalIgnoreCase)
           || status.Equals("received", StringComparison.OrdinalIgnoreCase);

    private static JsonObject Project(JsonElement message)
    {
        var body = HotelClient.JsonText(message, "Body");
        return new JsonObject
        {
            ["id"] = HotelClient.JsonText(message, "Id"),
            ["direction"] = HotelClient.JsonText(message, "Direction"),
            ["channel"] = HotelClient.JsonText(message, "Channel"),
            ["status"] = HotelClient.JsonText(message, "Status"),
            ["from"] = HotelClient.JsonText(message, "From"),
            ["to"] = HotelClient.JsonText(message, "To"),
            ["subject"] = HotelClient.JsonText(message, "Subject"),
            ["kind"] = HotelClient.JsonText(message, "Kind"),
            ["bookingId"] = HotelClient.JsonText(message, "BookingId"),
            ["year"] = HotelClient.JsonInt(message, "Year"),
            ["invoiceNumber"] = HotelClient.JsonText(message, "InvoiceNumber"),
            ["relayedAt"] = HotelClient.JsonText(message, "RelayedAt"),
            ["body"] = body is null || body.Length <= 240 ? body : body[..240]
        };
    }
}
