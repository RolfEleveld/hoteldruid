using System.Net.WebSockets;
using System.Text;

namespace HotelDruid.Channels;

/// <summary>
/// Outbound hosted-agent bridge. The hotel opens HTTPS (or loopback HTTP in
/// tests) to the hosted agent. Incoming work is posted to the local hotel API
/// and acknowledged only after that API confirms the action.
/// </summary>
public sealed class ChannelHostedBridge
{
    private readonly ChannelAgentClient _client;
    private readonly ChannelFileStore _store;
    private readonly ChannelAgentSettings _settings;
    private readonly string _hostedUrl;
    private readonly string _hotelToken;
    private readonly SemaphoreSlim _send = new(1, 1);

    public ChannelHostedBridge(
        ChannelAgentClient client,
        ChannelFileStore store,
        ChannelAgentSettings settings,
        string hostedUrl,
        string hotelToken)
    {
        _client = client;
        _store = store;
        _settings = settings;
        _hostedUrl = hostedUrl.Trim().TrimEnd('/');
        _hotelToken = hotelToken;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await RunSessionAsync(cancellationToken);
                delay = TimeSpan.FromSeconds(2);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                await Task.Delay(delay, cancellationToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
            }
        }
    }

    public async Task RunSessionAsync(CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + _hotelToken);
        var uri = BridgeUri(_hostedUrl);
        await socket.ConnectAsync(uri, cancellationToken);
        await PublishSnapshotsAsync(socket, cancellationToken);
        await PublishReportsAsync(socket, cancellationToken);
        var pump = PumpHotelAsync(socket, cancellationToken);

        var buffer = new byte[64 * 1024];
        var pending = new MemoryStream();
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                pending.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;

                var json = Encoding.UTF8.GetString(pending.ToArray());
                pending.SetLength(0);
                var envelope = ChannelHostJson.Deserialize(json);
                if (envelope is null)
                    continue;
                await HandleAsync(socket, envelope, cancellationToken);
            }
        }
        finally
        {
            try { await pump; } catch (OperationCanceledException) { } catch (WebSocketException) { }
        }
    }

    private async Task PumpHotelAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                if (socket.State != WebSocketState.Open)
                    return;
                await PublishSnapshotsAsync(socket, cancellationToken);
                await PublishReportsAsync(socket, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Keep the bridge alive. The next loop republishes snapshots and reports.
            }
        }
    }

    private async Task PublishReportsAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var reports = await _client.GetAsync<List<ChannelBookingReport>>(_settings, "/api/channels/booking-reports", cancellationToken) ?? [];
        foreach (var report in reports)
        {
            if (!string.Equals(report.Status, ChannelLimits.ReportPending, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(report.Status, ChannelLimits.ReportFailed, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(report.Status, ChannelLimits.ReportDryRun, StringComparison.OrdinalIgnoreCase))
                continue;
            await SendAsync(socket, ChannelHostEvents.BookingReportRequested, new ChannelHostBookingReport
            {
                Id = report.Id,
                ChannelId = report.ChannelId,
                BookingReference = report.BookingReference,
                RoomReservationId = report.RoomReservationId,
                Kind = report.Kind,
                WaivedFees = report.WaivedFees
            }, cancellationToken);
        }
    }

    public async Task PublishSnapshotsAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var snapshots = await _client.GetAsync<List<ChannelAvailabilitySnapshot>>(
            _settings, "/api/channels/availability/snapshots", cancellationToken) ?? [];
        foreach (var snapshot in snapshots)
        {
            if (string.IsNullOrWhiteSpace(snapshot.Hash))
                snapshot.Hash = ChannelSnapshotHash.Availability(snapshot);
            var publish = new ChannelHostAvailabilityPublish
            {
                ChannelId = snapshot.ChannelId,
                From = snapshot.From,
                To = snapshot.To,
                Hash = snapshot.Hash,
                Version = snapshot.Version,
                Snapshot = snapshot
            };
            await SendAsync(socket, ChannelHostEvents.AvailabilityPublished, publish, cancellationToken);
        }

        var offers = await _client.GetAsync<List<ChannelOffer>>(_settings, "/api/channels/offers", cancellationToken) ?? [];
        var ratePlans = await _client.GetAsync<List<ChannelRoomRatePlans>>(_settings, "/api/channels/rate-plans", cancellationToken) ?? [];
        var roomTypes = await _client.GetAsync<List<ChannelRoomType>>(_settings, "/api/channels/room-types", cancellationToken) ?? [];
        var offerRates = await _client.GetAsync<List<ChannelOfferRateSnapshot>>(_settings, "/api/channels/offer-rates", cancellationToken) ?? [];
        var channels = await _client.GetAsync<List<ChannelRecord>>(_settings, "/api/channels", cancellationToken) ?? [];
        foreach (var channelId in snapshots.Select(row => row.ChannelId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var channelRates = offerRates.FirstOrDefault(row => string.Equals(row.ChannelId, channelId, StringComparison.OrdinalIgnoreCase));
            var channel = channels.FirstOrDefault(row => string.Equals(row.Id, channelId, StringComparison.OrdinalIgnoreCase));
            var currency = channelRates?.Currency ?? "EUR";
            var needsApproval = channelRates?.NeedsApproval ?? channel?.NeedsApproval ?? true;
            var ratesForChannel = channelRates?.Offers ?? [];
            var hash = ChannelSnapshotHash.Rates(channelId, offers, ratePlans, currency, needsApproval, roomTypes, ratesForChannel);
            var publish = new ChannelHostRatesPublish
            {
                ChannelId = channelId,
                Hash = hash,
                Version = 1,
                Offers = offers,
                RatePlans = ratePlans,
                Currency = currency,
                NeedsApproval = needsApproval,
                RoomTypes = roomTypes,
                OfferRates = ratesForChannel
            };
            await SendAsync(socket, ChannelHostEvents.RatesPublished, publish, cancellationToken);
        }

        var mapping = await _client.GetAsync<ChannelBookingMapping>(_settings, "/api/channels/booking-mapping", cancellationToken);
        if (mapping is not null && !string.IsNullOrWhiteSpace(mapping.ChannelId))
            await SendAsync(socket, ChannelHostEvents.BookingMappingPublished, mapping, cancellationToken);

        var google = await _client.GetAsync<ChannelGoogleMapping>(_settings, "/api/channels/google-mapping", cancellationToken);
        if (google is not null && !string.IsNullOrWhiteSpace(google.ChannelId))
            await SendAsync(socket, ChannelHostEvents.GoogleMappingPublished, google, cancellationToken);

        var expedia = await _client.GetAsync<ChannelExpediaMapping>(_settings, "/api/channels/expedia-mapping", cancellationToken);
        if (expedia is not null && !string.IsNullOrWhiteSpace(expedia.ChannelId))
            await SendAsync(socket, ChannelHostEvents.ExpediaMappingPublished, expedia, cancellationToken);

        var airbnb = await _client.GetAsync<ChannelAirbnbMapping>(_settings, "/api/channels/airbnb-mapping", cancellationToken);
        if (airbnb is not null && !string.IsNullOrWhiteSpace(airbnb.ChannelId))
            await SendAsync(socket, ChannelHostEvents.AirbnbMappingPublished, airbnb, cancellationToken);
    }

    private async Task HandleAsync(ClientWebSocket socket, ChannelHostEnvelope envelope, CancellationToken cancellationToken)
    {
        if (string.Equals(envelope.Type, ChannelHostEvents.Heartbeat, StringComparison.OrdinalIgnoreCase))
        {
            await SendAsync(socket, ChannelHostEvents.Heartbeat, new { ok = true }, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.ReservationRequested, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelHostRequestPayload>(envelope);
            if (payload is null)
                return;
            var result = await ProcessAsync(payload, cancellationToken);
            await SendAsync(socket, ChannelHostEvents.ReservationProcessed, result, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.BookingStatePublished, StringComparison.OrdinalIgnoreCase))
        {
            var state = ChannelHostJson.Payload<ChannelBookingDeliveryState>(envelope);
            if (state is not null)
                await _client.PostAsync(_settings, "/api/channels/booking-status", state, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.GoogleStatePublished, StringComparison.OrdinalIgnoreCase))
        {
            var state = ChannelHostJson.Payload<ChannelGoogleDeliveryState>(envelope);
            if (state is not null)
                await _client.PostAsync(_settings, "/api/channels/google-status", state, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.ExpediaStatePublished, StringComparison.OrdinalIgnoreCase))
        {
            var state = ChannelHostJson.Payload<ChannelExpediaDeliveryState>(envelope);
            if (state is not null)
                await _client.PostAsync(_settings, "/api/channels/expedia-status", state, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.AirbnbStatePublished, StringComparison.OrdinalIgnoreCase))
        {
            var state = ChannelHostJson.Payload<ChannelAirbnbDeliveryState>(envelope);
            if (state is not null)
                await _client.PostAsync(_settings, "/api/channels/airbnb-status", state, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.BookingReportProcessed, StringComparison.OrdinalIgnoreCase))
        {
            var result = ChannelHostJson.Payload<ChannelHostBookingReportResult>(envelope);
            if (result is null || string.IsNullOrWhiteSpace(result.Id))
                return;
            await _client.PostAsync(_settings, "/api/channels/booking-reports/" + Uri.EscapeDataString(result.Id) + "/acked", result, cancellationToken);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.PendingPickup, StringComparison.OrdinalIgnoreCase))
        {
            var pickup = ChannelHostJson.Payload<ChannelHostPendingPickup>(envelope);
            if (pickup is null)
                return;
            var key = await _store.GetAsync<ChannelHotelKey>(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId);
            if (key is null || string.IsNullOrWhiteSpace(key.PrivateKeyPem))
                return;
            ChannelHostRequestPayload payload;
            try
            {
                payload = ChannelHostCrypto.Decrypt<ChannelHostRequestPayload>(key.PrivateKeyPem, pickup.Encrypted);
            }
            catch (Exception)
            {
                return;
            }

            var result = await ProcessAsync(payload, cancellationToken);
            await SendAsync(socket, ChannelHostEvents.PendingAcked, result, cancellationToken);
        }
    }

    private async Task<ChannelHostActionResult> ProcessAsync(ChannelHostRequestPayload payload, CancellationToken cancellationToken)
    {
        var (delivery, error) = await _client.PostReservationAsync(_settings, new ChannelIncomingReservation
        {
            Id = payload.RequestId,
            ChannelId = payload.ChannelId,
            BookingReference = payload.BookingReference,
            Arrival = payload.Arrival,
            Departure = payload.Departure,
            LastName = payload.LastName,
            FirstName = payload.FirstName,
            Email = payload.Email,
            Phone = payload.Phone,
            Note = payload.Notes,
            Guests = payload.Guests,
            OfferId = payload.OfferId,
            RoomTypeId = payload.RoomTypeId,
            RoomId = payload.RoomId,
            Kind = payload.RequestType,
            Event = payload.Event,
            GroupCode = payload.GroupCode,
            GroupName = payload.GroupName,
            Rooms = payload.Rooms ?? []
        }, cancellationToken);

        if (delivery is null)
        {
            return new ChannelHostActionResult
            {
                RequestId = payload.RequestId,
                Status = ChannelHostStatus.Declined,
                BookingReference = payload.BookingReference,
                Arrival = payload.Arrival,
                Departure = payload.Departure,
                Note = error
            };
        }

        return new ChannelHostActionResult
        {
            RequestId = payload.RequestId,
            Status = MapStatus(delivery.Status),
            ConfirmationCode = delivery.ConfirmationCode,
            BookingReference = delivery.BookingReference,
            Arrival = delivery.Arrival,
            Departure = delivery.Departure,
            BookingId = delivery.BookingId,
            Note = delivery.Note
        };
    }

    public static string MapStatus(string? status)
    {
        if (string.Equals(status, ChannelLimits.StatusCancelled, StringComparison.OrdinalIgnoreCase))
            return ChannelHostStatus.Cancelled;
        if (string.Equals(status, ChannelLimits.StatusConfirmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, ChannelLimits.StatusDuplicate, StringComparison.OrdinalIgnoreCase))
            return ChannelHostStatus.Confirmed;
        if (string.Equals(status, ChannelLimits.StatusConflict, StringComparison.OrdinalIgnoreCase))
            return ChannelHostStatus.ConflictWaitingList;
        if (string.Equals(status, ChannelLimits.StatusWaiting, StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, ChannelLimits.StatusReceived, StringComparison.OrdinalIgnoreCase))
            return ChannelHostStatus.IncomingWaitingApproval;
        return ChannelHostStatus.Declined;
    }

    public static Uri BridgeUri(string hostedUrl)
    {
        var root = hostedUrl.Trim().TrimEnd('/');
        if (root.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            root = "wss://" + root["https://".Length..];
        else if (root.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            root = "ws://" + root["http://".Length..];
        else if (!root.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
            && !root.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            root = "wss://" + root;
        return new Uri(root + "/ws/hotel");
    }

    private async Task SendAsync(ClientWebSocket socket, string type, object payload, CancellationToken cancellationToken)
    {
        var json = ChannelHostJson.Serialize(ChannelHostJson.Envelope(type, payload));
        var bytes = Encoding.UTF8.GetBytes(json);
        await _send.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
        }
        finally
        {
            _send.Release();
        }
    }
}
