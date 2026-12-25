using System.Globalization;
using System.Text;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed class DispatchMessageStorage
{
    public string? Direction { get; set; }
    public string? Channel { get; set; }
    public string? To { get; set; }
    public string? From { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime? DeliverBy { get; set; }
    public string? Subject { get; set; }
    public string? Body { get; set; }
    public string? Attachments { get; set; }
    public string? BookingId { get; set; }
    public int? Year { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? Status { get; set; }
    public DateTime? RelayedAt { get; set; }
    public string? Eml { get; set; }
    public string? Kind { get; set; }
}

public sealed class DispatchEventStorage
{
    public long Cursor { get; set; }
    public string Topic { get; set; } = "";
    public string? MessageId { get; set; }
    public DateTime At { get; set; }
}

public sealed class DispatchCursorStorage
{
    public long Value { get; set; }
}

/// <summary>
/// The batch inbox and outbox. An integrator reads the cursor and writes the relay time.
/// The hotel does not call a channel.
/// </summary>
public sealed class DispatchService
{
    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _config;
    private readonly IFinancialPostingService _ledger;
    private readonly IAccountChart _chart;
    private readonly ITariffResolutionService _tariffs;
    private readonly BookingService _bookings;
    private readonly SemaphoreSlim _cursor = new(1, 1);

    public DispatchService(
        IKeyValueStore store,
        ISystemConfigurationStore config,
        IFinancialPostingService ledger,
        IAccountChart chart,
        ITariffResolutionService tariffs,
        BookingService bookings)
    {
        _store = store;
        _config = config;
        _ledger = ledger;
        _chart = chart;
        _tariffs = tariffs;
        _bookings = bookings;
    }

    public async Task<DispatchMessageDto> EnqueueAsync(DispatchMessageStorage message, string topic)
    {
        message.RequestedAt = message.RequestedAt == default ? DateTime.UtcNow : message.RequestedAt;
        message.Status ??= message.Direction == "in" ? "review" : "ready";
        var id = await _store.CreateAsync("dispatch_messages", Guid.NewGuid().ToString("N"), message);
        await PublishAsync(topic, id);
        if (string.Equals(message.Kind, "booking-request", StringComparison.OrdinalIgnoreCase))
            await PublishAsync(DispatchTopics.BookingRequest, id);
        if (string.Equals(message.Direction, "in", StringComparison.OrdinalIgnoreCase))
            await EnsureIncomingBookingAsync(id, message);
        return ToDto(id, message);
    }

    /// <summary>
    /// Turns waiting outside booking requests into Incoming bookings once.
    /// Existing review rows from before this change are included.
    /// </summary>
    public async Task<int> EnsureWaitingRequestsAsync()
    {
        var created = 0;
        var index = await _store.GetIndexAsync("dispatch_messages");
        foreach (var entry in index)
        {
            var message = await _store.GetAsync<DispatchMessageStorage>("dispatch_messages", entry.Value);
            if (message is null)
                continue;
            if (!string.Equals(message.Direction, "in", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(message.Status, "review", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(message.BookingId))
                continue;
            if (await EnsureIncomingBookingAsync(entry.Value, message))
                created++;
        }

        return created;
    }

    public async Task<List<DispatchMessageDto>> ListAsync(string? status, string? channel, string? direction)
    {
        var index = await _store.GetIndexAsync("dispatch_messages");
        var rows = new List<DispatchMessageDto>();
        foreach (var entry in index)
        {
            var message = await _store.GetAsync<DispatchMessageStorage>("dispatch_messages", entry.Value);
            if (message is null)
                continue;
            if (status is not null && !string.Equals(message.Status, status, StringComparison.OrdinalIgnoreCase))
                continue;
            if (channel is not null && !string.Equals(message.Channel, channel, StringComparison.OrdinalIgnoreCase))
                continue;
            if (direction is not null && !string.Equals(message.Direction, direction, StringComparison.OrdinalIgnoreCase))
                continue;
            rows.Add(ToDto(entry.Value, message));
        }
        return rows.OrderBy(row => row.RequestedAt).ToList();
    }

    public Task<DispatchMessageStorage?> FindAsync(string id)
        => _store.GetAsync<DispatchMessageStorage>("dispatch_messages", id);

    public static string MailFile(DispatchMessageStorage message)
    {
        if (!string.IsNullOrWhiteSpace(message.Eml))
            return message.Eml;

        var written = message.RequestedAt == default ? DateTime.UtcNow : message.RequestedAt;
        var sb = new StringBuilder();
        sb.AppendLine("MIME-Version: 1.0");
        sb.AppendLine($"Date: {written:R}");
        if (!string.IsNullOrWhiteSpace(message.From))
            sb.AppendLine($"From: {message.From}");
        if (!string.IsNullOrWhiteSpace(message.To))
            sb.AppendLine($"To: {message.To}");
        if (!string.IsNullOrWhiteSpace(message.Subject))
            sb.AppendLine($"Subject: {message.Subject}");
        sb.AppendLine("Content-Type: text/html; charset=utf-8");
        sb.AppendLine();
        sb.Append(message.Body ?? string.Empty);
        return sb.ToString();
    }

    public static string MailFileName(string id, DispatchMessageStorage message)
    {
        var stem = string.IsNullOrWhiteSpace(message.InvoiceNumber) ? id : message.InvoiceNumber;
        var safe = new string(stem.Where(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_').ToArray());
        return (string.IsNullOrWhiteSpace(safe) ? "message" : safe) + ".eml";
    }

    public async Task<DispatchMessageDto?> RelayAsync(string id, DateTime? relayedAt)
    {
        var message = await _store.GetAsync<DispatchMessageStorage>("dispatch_messages", id);
        if (message is null)
            return null;
        message.Status = "relayed";
        message.RelayedAt = relayedAt ?? DateTime.UtcNow;
        await _store.UpdateAsync("dispatch_messages", id, message);
        await PublishAsync(DispatchTopics.OutgoingRelayed, id);
        return ToDto(id, message);
    }

    public async Task<List<DispatchEventDto>> EventsAsync(long after)
    {
        var index = await _store.GetIndexAsync("dispatch_events");
        var rows = new List<DispatchEventDto>();
        foreach (var entry in index)
        {
            var stored = await _store.GetAsync<DispatchEventStorage>("dispatch_events", entry.Value);
            if (stored is null || stored.Cursor <= after)
                continue;
            rows.Add(new DispatchEventDto(stored.Cursor, stored.Topic, stored.MessageId, stored.At));
        }
        return rows.OrderBy(row => row.Cursor).ToList();
    }

    public async Task<DispatchMessageDto> EnqueueDocumentAsync(DocumentContext context, string html, string eml, string documentType)
    {
        var channel = "email";
        var footer = QrFooter(context);
        var confirmationShown = !string.IsNullOrWhiteSpace(context.BookingConfirmationQrCode)
            && html.Contains(context.BookingConfirmationQrCode, StringComparison.Ordinal);
        var alreadyShown = confirmationShown
            || (!string.IsNullOrWhiteSpace(context.BookingQrCode)
                && html.Contains(context.BookingQrCode, StringComparison.Ordinal));
        var body = alreadyShown || footer.Length == 0 ? html : html + footer;
        var message = new DispatchMessageStorage
        {
            Direction = "out",
            Channel = channel,
            To = context.ClientEmail,
            From = context.HotelEmail,
            DeliverBy = DateTime.UtcNow,
            Subject = $"{documentType} {context.InvoiceNumber} {context.BookingReference}".Trim(),
            Body = body,
            BookingId = context.BookingId,
            Year = context.BookingYear,
            InvoiceNumber = context.InvoiceNumber,
            Kind = documentType,
            Eml = eml,
            Status = "ready"
        };
        return await EnqueueAsync(message, DispatchTopics.OutgoingReady);
    }

    public async Task<(DispatchMessageDto? Message, string? Error)> AcceptAsync(string id)
    {
        var message = await _store.GetAsync<DispatchMessageStorage>("dispatch_messages", id);
        if (message is null)
            return (null, "missing");
        if (!string.Equals(message.Direction, "in", StringComparison.OrdinalIgnoreCase))
            return (ToDto(id, message), "not-incoming");
        if (string.Equals(message.Status, "confirmed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(message.BookingId))
            return (ToDto(id, message), null);

        await EnsureIncomingBookingAsync(id, message);
        message = await _store.GetAsync<DispatchMessageStorage>("dispatch_messages", id) ?? message;
        if (string.IsNullOrWhiteSpace(message.BookingId))
            return (ToDto(id, message), "waiting");

        var booking = await _store.GetAsync<BookingStorageModel>("bookings", message.BookingId);
        if (booking is null)
            return (ToDto(id, message), "waiting");
        if (string.IsNullOrWhiteSpace(booking.RoomId) || booking.ArrivalDate is null || booking.DepartureDate is null)
            return (ToDto(id, message), "waiting");

        var request = ReadRequest(message);
        var (confirmed, error, status) = await _bookings.ConfirmAsync(message.BookingId);
        if (status == 409 && error == BookingService.OverlapError)
            return (ToDto(id, message), "overlap");
        if (confirmed is null || error is not null)
            return (ToDto(id, message), error ?? "waiting");

        await ResolveTariffAsync(confirmed);
        await _bookings.SaveAsync(message.BookingId, confirmed, refuseOverlap: false);
        await PostStayAsync(message.BookingId, confirmed);

        message.Status = "confirmed";
        message.Year = confirmed.Year;
        await _store.UpdateAsync("dispatch_messages", id, message);
        await PublishAsync(DispatchTopics.BookingConfirmed, id);

        var confirmation = new DispatchMessageStorage
        {
            Direction = "out",
            Channel = string.IsNullOrWhiteSpace(message.Channel) ? "email" : message.Channel,
            To = request?.Email ?? message.From,
            From = message.To,
            Subject = $"Booking {message.BookingId}",
            Body = $"Your stay from {confirmed.ArrivalDate:yyyy-MM-dd} is confirmed. Booking {message.BookingId}.",
            BookingId = message.BookingId,
            Year = confirmed.Year,
            Kind = "confirmation",
            Status = "ready"
        };
        await EnqueueAsync(confirmation, DispatchTopics.OutgoingReady);
        return (ToDto(id, message), null);
    }

    public async Task<int> ProcessReadyAsync()
    {
        await EnsureWaitingRequestsAsync();
        var config = await _config.GetAsync();
        if (config is null || !config.MessageAutomation)
            return 0;

        var done = 0;
        foreach (var (bookingId, booking) in await IncomingOutsideBookingsAsync())
        {
            if (string.IsNullOrWhiteSpace(booking.ClientId) || booking.ArrivalDate is null || booking.DepartureDate is null || string.IsNullOrWhiteSpace(booking.RoomId))
                continue;
            var messageId = await FindMessageIdForBookingAsync(bookingId);
            if (messageId is not null)
            {
                var (_, error) = await AcceptAsync(messageId);
                if (error is null)
                    done++;
                continue;
            }

            var (confirmed, errorConfirm, _) = await _bookings.ConfirmAsync(bookingId);
            if (confirmed is null || errorConfirm is not null)
                continue;
            await ResolveTariffAsync(confirmed);
            await _bookings.SaveAsync(bookingId, confirmed, refuseOverlap: false);
            await PostStayAsync(bookingId, confirmed);
            done++;
        }

        return done;
    }

    private async Task<bool> EnsureIncomingBookingAsync(string messageId, DispatchMessageStorage message)
    {
        if (!string.IsNullOrWhiteSpace(message.BookingId))
            return false;
        if (!IsBookingRequest(message))
            return false;

        var request = ReadRequest(message);
        if (request?.Arrival is null || request.Departure is null || request.Departure <= request.Arrival)
            return false;

        var lastName = string.IsNullOrWhiteSpace(request.LastName) ? "Guest" : request.LastName.Trim();
        var client = new ClientStorageModel
        {
            LastName = lastName,
            FirstName = request.FirstName?.Trim(),
            Email = request.Email ?? message.From,
            CreatedAt = DateTime.UtcNow
        };
        var clientId = await _store.CreateAsync("clients", $"{client.LastName}_{Guid.NewGuid():N}", client);
        var year = request.Arrival.Value.Year;
        var source = string.IsNullOrWhiteSpace(message.Channel) ? "dispatch" : message.Channel.Trim();
        var booking = new BookingStorageModel
        {
            Year = year,
            ClientId = clientId,
            RoomId = string.IsNullOrWhiteSpace(request.RoomId) ? null : request.RoomId,
            ArrivalDate = request.Arrival,
            DepartureDate = request.Departure,
            Status = "Incoming",
            ExpectedGuestCount = request.Guests ?? 1,
            ActualGuestCount = request.Guests,
            Source = source,
            ExternalReference = string.IsNullOrWhiteSpace(request.ExternalReference) ? messageId : request.ExternalReference.Trim(),
            Notes = "Outside request waiting on Received.",
            EntryTime = DateTime.UtcNow
        };
        await ResolveTariffAsync(booking);
        if (!string.IsNullOrWhiteSpace(booking.RoomId)
            && booking.ArrivalDate is not null
            && booking.DepartureDate is not null
            && await _bookings.RoomTakenAsync(booking.RoomId, booking.ArrivalDate.Value, booking.DepartureDate.Value, exceptId: null))
        {
            booking.Notes = (booking.Notes + " Conflict: the room is not free for those nights.").Trim();
        }

        var (bookingId, _) = await _bookings.CreateAsync($"{year}_{Guid.NewGuid():N}", booking, refuseOverlap: false);
        message.BookingId = bookingId;
        message.Year = year;
        await _store.UpdateAsync("dispatch_messages", messageId, message);
        return true;
    }

    private async Task<List<(string Id, BookingStorageModel Booking)>> IncomingOutsideBookingsAsync()
    {
        var rows = new List<(string, BookingStorageModel)>();
        foreach (var id in (await _store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await _store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null || booking.DeletedAt.HasValue)
                continue;
            if (!BookingService.IsIncoming(booking.Status))
                continue;
            if (!BookingService.IsOutsideSource(booking.Source) && !string.Equals(booking.Source, "dispatch", StringComparison.OrdinalIgnoreCase))
                continue;
            rows.Add((id, booking));
        }

        return rows;
    }

    private async Task<string?> FindMessageIdForBookingAsync(string bookingId)
    {
        foreach (var entry in await _store.GetIndexAsync("dispatch_messages"))
        {
            var message = await _store.GetAsync<DispatchMessageStorage>("dispatch_messages", entry.Value);
            if (message is not null && string.Equals(message.BookingId, bookingId, StringComparison.OrdinalIgnoreCase))
                return entry.Value;
        }

        return null;
    }

    private static bool IsBookingRequest(DispatchMessageStorage message)
    {
        if (string.Equals(message.Kind, "booking-request", StringComparison.OrdinalIgnoreCase))
            return true;
        var request = ReadRequest(message);
        return request is not null && request.Arrival is not null && request.Departure is not null;
    }

    private static BookingRequest? ReadRequest(DispatchMessageStorage message)
    {
        try
        {
            return JsonSerializer.Deserialize<BookingRequest>(message.Body ?? "", new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task ResolveTariffAsync(BookingStorageModel booking)
    {
        if (string.IsNullOrWhiteSpace(booking.RoomId) || booking.ArrivalDate is null || booking.DepartureDate is null)
            return;
        var guests = booking.ActualGuestCount ?? booking.ExpectedGuestCount ?? 1;
        var result = await _tariffs.ResolveAsync(booking.RoomId, booking.ArrivalDate.Value, booking.DepartureDate.Value, guests);
        booking.TariffId = result?.TariffId;
        booking.TariffTotalPrice = result?.TotalPrice;
    }

    private async Task PostStayAsync(string bookingId, BookingStorageModel booking)
    {
        var total = Convert.ToDecimal(booking.TariffTotalPrice ?? 0);
        if (total <= 0)
            return;
        var chart = await _chart.CurrentAsync();
        await _ledger.PostBalancedAsync(
            DateTime.UtcNow,
            "booking_stay_charge",
            "Stay charge from an accepted inbox request",
            total,
            chart.GuestLedger,
            "asset",
            chart.RoomRevenue,
            "revenue",
            bookingId: bookingId,
            sourceType: "booking",
            sourceId: bookingId);
    }

    private async Task PublishAsync(string topic, string messageId)
    {
        await _cursor.WaitAsync();
        try
        {
            var index = await _store.GetIndexAsync("dispatch_cursor");
            DispatchCursorStorage stored;
            string cursorId;
            if (!index.TryGetValue("cursor", out cursorId!))
            {
                stored = new DispatchCursorStorage { Value = 1 };
                cursorId = await _store.CreateAsync("dispatch_cursor", "cursor", stored);
            }
            else
            {
                stored = await _store.GetAsync<DispatchCursorStorage>("dispatch_cursor", cursorId) ?? new DispatchCursorStorage();
                stored.Value++;
                await _store.UpdateAsync("dispatch_cursor", cursorId, stored);
            }
            var ev = new DispatchEventStorage
            {
                Cursor = stored.Value,
                Topic = topic,
                MessageId = messageId,
                At = DateTime.UtcNow
            };
            await _store.CreateAsync("dispatch_events", stored.Value.ToString("D12", CultureInfo.InvariantCulture), ev);
        }
        finally
        {
            _cursor.Release();
        }
    }

    private static string QrFooter(DocumentContext context)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(context.BookingConfirmationCode))
            parts.Add($"<p style=\"font-family:Consolas,'Courier New',monospace\">{System.Net.WebUtility.HtmlEncode(context.BookingConfirmationCode)}</p>");
        if (!string.IsNullOrWhiteSpace(context.BookingConfirmationQrCode))
            parts.Add($"<p>Confirmation</p><img alt=\"confirmation\" src=\"{context.BookingConfirmationQrCode}\" />");
        else if (!string.IsNullOrWhiteSpace(context.BookingQrCode))
            parts.Add($"<p>Booking</p><img alt=\"booking\" src=\"{context.BookingQrCode}\" />");
        return parts.Count == 0 ? "" : "<div>" + string.Join("", parts) + "</div>";
    }

    public static DispatchMessageDto ToDto(string id, DispatchMessageStorage message) => new(
        id,
        message.Direction,
        message.Channel,
        message.To,
        message.From,
        message.RequestedAt,
        message.DeliverBy,
        message.Subject,
        message.Body,
        message.Attachments,
        message.BookingId,
        message.Year,
        message.InvoiceNumber,
        message.Status,
        message.RelayedAt,
        message.Eml,
        message.Kind);

    private sealed class BookingRequest
    {
        public string? LastName { get; set; }
        public string? FirstName { get; set; }
        public string? Email { get; set; }
        public DateOnly? Arrival { get; set; }
        public DateOnly? Departure { get; set; }
        public string? RoomId { get; set; }
        public int? Guests { get; set; }
        public string? ExternalReference { get; set; }
    }
}
