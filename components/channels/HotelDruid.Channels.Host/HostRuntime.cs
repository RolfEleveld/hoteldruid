using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public sealed class HostRuntime
{
    private readonly HostFileStore _store;
    private readonly HostOptions _options;
    private readonly HostGoogleAri _google;
    private readonly HostBookingCom _booking;
    private readonly HostExpedia _expedia;
    private readonly HostAirbnb _airbnb;
    private readonly HostWebsite _website;
    private readonly ConcurrentDictionary<string, HotelSocket> _hotels = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ChannelHostActionResult>> _waiters = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RateWindow> _rates = new(StringComparer.OrdinalIgnoreCase);

    public HostRuntime(
        HostFileStore store,
        HostOptions options,
        HostGoogleAri google,
        HostBookingCom booking,
        HostExpedia expedia,
        HostAirbnb airbnb,
        HostWebsite website)
    {
        _store = store;
        _options = options;
        _google = google;
        _booking = booking;
        _expedia = expedia;
        _airbnb = airbnb;
        _website = website;
    }

    public HostFileStore Store => _store;
    public HostOptions Options => _options;

    public bool HotelOnline(string hotelId)
        => _hotels.TryGetValue(hotelId, out var socket) && socket.Socket.State == WebSocketState.Open;

    public async Task SweepAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var pending in await _store.ListAsync<HostPendingRecord>(HostCollections.Pending))
        {
            if (pending.ExpiresAtUtc <= now)
            {
                await _store.DeleteAsync(HostCollections.Pending, pending.RequestId);
                var delivery = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, pending.RequestId);
                if (delivery is not null && delivery.Status == ChannelHostStatus.PendingAtAgent)
                {
                    delivery.Status = ChannelHostStatus.Declined;
                    delivery.CompletedAtUtc = now;
                    await _store.SaveAsync(HostCollections.Deliveries, delivery.RequestId, delivery);
                }
            }
        }

        foreach (var cache in await _store.ListAsync<HostCachedAvailability>(HostCollections.Availability))
        {
            if (cache.ExpiresAtUtc <= now || Past(cache.To, today))
                await _store.DeleteAsync(HostCollections.Availability, cache.ChannelId);
        }

        foreach (var cache in await _store.ListAsync<HostCachedRates>(HostCollections.Rates))
        {
            if (cache.ExpiresAtUtc <= now)
                await _store.DeleteAsync(HostCollections.Rates, cache.ChannelId);
        }
    }

    public async Task<(HostHotelRecord? Hotel, string? Error)> SavePublicKeyAsync(string hotelId, string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem) || !pem.Contains("BEGIN", StringComparison.Ordinal))
            return (null, "public-key-required");
        var id = string.IsNullOrWhiteSpace(hotelId) ? "hotel" : hotelId.Trim();
        var hotel = await _store.GetAsync<HostHotelRecord>(HostCollections.Hotels, id) ?? new HostHotelRecord { Id = id };
        hotel.PublicKeyPem = pem.Trim();
        hotel.PublicKeyAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(HostCollections.Hotels, hotel.Id, hotel);
        return (hotel, null);
    }

    public async Task<(HostCachedAvailability? Cache, bool Changed, string? Error)> PublishAvailabilityAsync(ChannelHostAvailabilityPublish incoming)
    {
        await SweepAsync();
        if (string.IsNullOrWhiteSpace(incoming.ChannelId) || incoming.Snapshot is null)
            return (null, false, "snapshot-required");
        var hash = string.IsNullOrWhiteSpace(incoming.Hash)
            ? ChannelSnapshotHash.Availability(incoming.Snapshot)
            : incoming.Hash.Trim();
        var stored = await _store.GetAsync<HostCachedAvailability>(HostCollections.Availability, incoming.ChannelId);
        if (stored is not null && string.Equals(stored.Hash, hash, StringComparison.OrdinalIgnoreCase))
            return (stored, false, null);

        var cache = new HostCachedAvailability
        {
            ChannelId = incoming.ChannelId.Trim(),
            From = incoming.Snapshot.From,
            To = incoming.Snapshot.To,
            Hash = hash,
            Version = incoming.Version > 0 ? incoming.Version : (stored?.Version ?? 0) + 1,
            PublishedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(_options.CacheHours),
            Snapshot = incoming.Snapshot
        };
        cache.Snapshot.Hash = hash;
        cache.Snapshot.Version = cache.Version;
        await _store.SaveAsync(HostCollections.Availability, cache.ChannelId, cache);
        await NotifyConnectorsAsync(cache.ChannelId);
        return (cache, true, null);
    }

    public async Task<(HostCachedRates? Cache, bool Changed, string? Error)> PublishRatesAsync(ChannelHostRatesPublish incoming)
    {
        await SweepAsync();
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, false, "channel-required");
        var hash = string.IsNullOrWhiteSpace(incoming.Hash)
            ? ChannelSnapshotHash.Rates(
                incoming.ChannelId,
                incoming.Offers,
                incoming.RatePlans,
                incoming.Currency,
                incoming.NeedsApproval,
                incoming.RoomTypes,
                incoming.OfferRates)
            : incoming.Hash.Trim();
        var stored = await _store.GetAsync<HostCachedRates>(HostCollections.Rates, incoming.ChannelId);
        if (stored is not null && string.Equals(stored.Hash, hash, StringComparison.OrdinalIgnoreCase))
            return (stored, false, null);

        var cache = new HostCachedRates
        {
            ChannelId = incoming.ChannelId.Trim(),
            Hash = hash,
            Version = incoming.Version > 0 ? incoming.Version : (stored?.Version ?? 0) + 1,
            PublishedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(_options.CacheHours),
            Offers = incoming.Offers,
            RatePlans = incoming.RatePlans,
            Currency = string.IsNullOrWhiteSpace(incoming.Currency) ? "EUR" : incoming.Currency.Trim(),
            NeedsApproval = incoming.NeedsApproval,
            RoomTypes = incoming.RoomTypes,
            OfferRates = incoming.OfferRates
        };
        await _store.SaveAsync(HostCollections.Rates, cache.ChannelId, cache);
        await NotifyConnectorsAsync(cache.ChannelId);
        return (cache, true, null);
    }

    private async Task NotifyConnectorsAsync(string channelId)
    {
        try
        {
            await _google.OnChannelPublishedAsync(channelId);
        }
        catch (Exception)
        {
        }

        try
        {
            await _booking.OnChannelPublishedAsync(channelId);
        }
        catch (Exception)
        {
        }

        try
        {
            await _expedia.OnChannelPublishedAsync(channelId);
        }
        catch (Exception)
        {
        }

        try
        {
            await _airbnb.OnChannelPublishedAsync(channelId);
        }
        catch (Exception)
        {
        }

        foreach (var hotelId in _hotels.Keys)
        {
            await PublishBookingStateAsync(hotelId);
            await PublishGoogleStateAsync(hotelId);
            await PublishExpediaStateAsync(hotelId);
            await PublishAirbnbStateAsync(hotelId);
        }
    }

    public async Task PollBookingEnabledAsync()
    {
        await _booking.PollEnabledAsync(HandoffBookingAsync);
        foreach (var hotelId in _hotels.Keys)
            await PublishBookingStateAsync(hotelId);
    }

    public async Task PollExpediaEnabledAsync()
    {
        await _expedia.PollEnabledAsync(HandoffExpediaAsync);
        foreach (var hotelId in _hotels.Keys)
            await PublishExpediaStateAsync(hotelId);
    }

    public async Task<(HostExpediaPollResult? Result, int Status, string? Error)> PollExpediaAsync(string hotelId)
    {
        var result = await _expedia.PollAsync(hotelId, HandoffExpediaAsync);
        await PublishExpediaStateAsync(hotelId);
        return result;
    }

    public async Task PollAirbnbEnabledAsync()
    {
        await _airbnb.PollEnabledAsync(HandoffAirbnbAsync);
        foreach (var hotelId in _hotels.Keys)
            await PublishAirbnbStateAsync(hotelId);
    }

    public async Task<(HostAirbnbPollResult? Result, int Status, string? Error)> PollAirbnbAsync(string hotelId)
    {
        var result = await _airbnb.PollAsync(hotelId, HandoffAirbnbAsync);
        await PublishAirbnbStateAsync(hotelId);
        return result;
    }

    public async Task<(HostBookingPollResult? Result, int Status, string? Error)> PollBookingAsync(string hotelId)
    {
        var result = await _booking.PollAsync(hotelId, HandoffBookingAsync);
        await PublishBookingStateAsync(hotelId);
        return result;
    }

    public async Task PublishBookingStateAsync(string hotelId)
    {
        var state = await _booking.DeliveryStateAsync(hotelId);
        if (state is null)
            return;
        await SendToHotelAsync(hotelId, ChannelHostEvents.BookingStatePublished, state);
    }

    public async Task PublishGoogleStateAsync(string hotelId)
    {
        var state = await _google.DeliveryStateAsync(hotelId);
        if (state is null)
            return;
        await SendToHotelAsync(hotelId, ChannelHostEvents.GoogleStatePublished, state);
    }

    public async Task PublishExpediaStateAsync(string hotelId)
    {
        var state = await _expedia.DeliveryStateAsync(hotelId);
        if (state is null)
            return;
        await SendToHotelAsync(hotelId, ChannelHostEvents.ExpediaStatePublished, state);
    }

    public async Task PublishAirbnbStateAsync(string hotelId)
    {
        var state = await _airbnb.DeliveryStateAsync(hotelId);
        if (state is null)
            return;
        await SendToHotelAsync(hotelId, ChannelHostEvents.AirbnbStatePublished, state);
    }

    private async Task PublishBookingMappingAsync(string hotelId, ChannelBookingMapping mapping)
    {
        var id = string.IsNullOrWhiteSpace(mapping.HotelId) ? hotelId : mapping.HotelId.Trim();
        var existing = await _booking.ReadAsync(id);
        await _booking.SaveAsync(id, new HostBookingTarget
        {
            HotelId = id,
            ChannelId = mapping.ChannelId,
            BookingHotelId = mapping.BookingHotelId,
            Username = mapping.Username,
            BaseUrl = existing?.Target.BaseUrl ?? HostBookingCom.DefaultBaseUrl,
            SecureBaseUrl = existing?.Target.SecureBaseUrl ?? HostBookingCom.DefaultSecureBaseUrl,
            CurrencyCode = mapping.CurrencyCode,
            HorizonDays = mapping.HorizonDays,
            RoomTypeMap = mapping.RoomTypeMap,
            RatePlanMap = mapping.RatePlanMap,
            Enabled = mapping.Enabled,
            DryRun = mapping.DryRun,
            ExchangePaymentDetails = ChannelLimits.ExchangeOtaPaymentDetails,
            ExchangePaymentDetailsLocked = true
        });
    }

    private async Task PublishGoogleMappingAsync(string hotelId, ChannelGoogleMapping mapping)
    {
        var id = string.IsNullOrWhiteSpace(mapping.HotelId) ? hotelId : mapping.HotelId.Trim();
        var existing = await _google.ReadAsync(id);
        await _google.SaveAsync(id, new HostGoogleAriTarget
        {
            HotelId = id,
            ChannelId = mapping.ChannelId,
            PartnerId = mapping.PartnerId,
            AccountId = mapping.AccountId,
            GoogleHotelId = mapping.GoogleHotelId,
            BaseUrl = existing?.Target.BaseUrl ?? HostGoogleAri.DefaultBaseUrl,
            LandingPageBaseUrl = mapping.LandingPageBaseUrl,
            PropertyName = mapping.PropertyName,
            Address = mapping.Address,
            City = mapping.City,
            CountryCode = mapping.CountryCode,
            CurrencyCode = mapping.CurrencyCode,
            Latitude = mapping.Latitude,
            Longitude = mapping.Longitude,
            Phone = mapping.Phone,
            HorizonDays = mapping.HorizonDays,
            RoomTypeMap = mapping.RoomTypeMap,
            RatePlanMap = mapping.RatePlanMap,
            Enabled = mapping.Enabled,
            DryRun = mapping.DryRun
        });
    }

    private async Task PublishExpediaMappingAsync(string hotelId, ChannelExpediaMapping mapping)
    {
        var id = string.IsNullOrWhiteSpace(mapping.HotelId) ? hotelId : mapping.HotelId.Trim();
        var existing = await _expedia.ReadAsync(id);
        await _expedia.SaveAsync(id, new HostExpediaTarget
        {
            HotelId = id,
            ChannelId = mapping.ChannelId,
            PropertyId = mapping.PropertyId,
            Username = mapping.Username,
            BaseUrl = existing?.Target.BaseUrl ?? HostExpedia.DefaultBaseUrl,
            CurrencyCode = mapping.CurrencyCode,
            HorizonDays = mapping.HorizonDays,
            RoomTypeMap = mapping.RoomTypeMap,
            RatePlanMap = mapping.RatePlanMap,
            Enabled = mapping.Enabled,
            DryRun = mapping.DryRun
        });
    }

    private async Task PublishAirbnbMappingAsync(string hotelId, ChannelAirbnbMapping mapping)
    {
        var id = string.IsNullOrWhiteSpace(mapping.HotelId) ? hotelId : mapping.HotelId.Trim();
        var existing = await _airbnb.ReadAsync(id);
        await _airbnb.SaveAsync(id, new HostAirbnbTarget
        {
            HotelId = id,
            ChannelId = mapping.ChannelId,
            ListingId = mapping.ListingId,
            ClientId = mapping.ClientId,
            BaseUrl = existing?.Target.BaseUrl ?? HostAirbnb.DefaultBaseUrl,
            CurrencyCode = mapping.CurrencyCode,
            HorizonDays = mapping.HorizonDays,
            RoomTypeMap = mapping.RoomTypeMap,
            RatePlanMap = mapping.RatePlanMap,
            Enabled = mapping.Enabled,
            DryRun = mapping.DryRun
        });
    }

    private async Task<HostIncomingHandoff> HandoffBookingAsync(HostBookingTarget target, HostBookingReservation reservation)
    {
        var rates = await ReadRatesAsync(target.ChannelId);
        var change = ChannelReservationRules.IsChangeEvent(reservation.Event);
        var kind = change || rates is not { NeedsApproval: false }
            ? ChannelLimits.KindReservation
            : ChannelLimits.KindBooking;
        var notes = reservation.Notes;
        if (string.Equals(reservation.Event, HostBookingEvents.Cancelled, StringComparison.OrdinalIgnoreCase))
            notes = string.IsNullOrWhiteSpace(notes) ? "cancelled" : "cancelled " + notes;
        else if (string.Equals(reservation.Event, HostBookingEvents.Modified, StringComparison.OrdinalIgnoreCase))
            notes = string.IsNullOrWhiteSpace(notes) ? "modified" : "modified " + notes;
        if (reservation.Amount is double amount)
            notes = (string.IsNullOrWhiteSpace(notes) ? "" : notes + " ") + amount.ToString("0.00") + " " + (reservation.Currency ?? rates?.Currency ?? "EUR");

        return await SubmitIncomingAsync(target.HotelId, new ChannelHostRequestPayload
        {
            RequestId = HostBookingCom.RequestId(target.ChannelId, reservation.BookingReference, reservation.Event),
            ChannelId = target.ChannelId,
            BookingReference = reservation.BookingReference,
            Arrival = reservation.Arrival,
            Departure = reservation.Departure,
            RequestType = kind,
            Event = ChannelReservationRules.NormalizeEvent(reservation.Event),
            LastName = reservation.LastName,
            FirstName = reservation.FirstName,
            Email = reservation.Email,
            Phone = reservation.Phone,
            Notes = notes,
            Guests = reservation.Guests,
            OfferId = reservation.OfferId,
            RoomTypeId = reservation.RoomTypeId,
            GroupCode = reservation.GroupCode,
            GroupName = reservation.GroupName,
            Rooms = reservation.Rooms.Select(room => new ChannelIncomingRoomStay
            {
                Index = room.Index,
                BookingReference = room.BookingReference,
                Arrival = room.Arrival,
                Departure = room.Departure,
                Guests = room.Guests,
                OfferId = room.OfferId,
                RoomTypeId = room.RoomTypeId
            }).ToList()
        });
    }

    private async Task<HostIncomingHandoff> HandoffExpediaAsync(HostExpediaTarget target, HostExpediaReservation reservation)
    {
        var notes = reservation.Notes;
        if (string.Equals(reservation.Event, HostExpediaEvents.Cancelled, StringComparison.OrdinalIgnoreCase))
            notes = string.IsNullOrWhiteSpace(notes) ? "cancelled" : "cancelled " + notes;
        else if (string.Equals(reservation.Event, HostExpediaEvents.Modified, StringComparison.OrdinalIgnoreCase))
            notes = string.IsNullOrWhiteSpace(notes) ? "modified" : "modified " + notes;

        var payload = _expedia.ToIncoming(target, reservation);
        payload.Notes = notes;
        payload.RequestType = ChannelLimits.KindReservation;
        return await SubmitIncomingAsync(target.HotelId, payload);
    }

    private async Task<HostIncomingHandoff> HandoffAirbnbAsync(HostAirbnbTarget target, HostAirbnbReservation reservation)
    {
        var notes = reservation.Notes;
        if (string.Equals(reservation.Event, HostAirbnbEvents.Cancelled, StringComparison.OrdinalIgnoreCase))
            notes = string.IsNullOrWhiteSpace(notes) ? "cancelled" : "cancelled " + notes;
        else if (string.Equals(reservation.Event, HostAirbnbEvents.Modified, StringComparison.OrdinalIgnoreCase))
            notes = string.IsNullOrWhiteSpace(notes) ? "modified" : "modified " + notes;

        var payload = _airbnb.ToIncoming(target, reservation);
        payload.Notes = notes;
        payload.RequestType = ChannelLimits.KindReservation;
        return await SubmitIncomingAsync(target.HotelId, payload);
    }

    public async Task<HostCachedAvailability?> ReadAvailabilityAsync(string channelId)
    {
        await SweepAsync();
        return await _store.GetAsync<HostCachedAvailability>(HostCollections.Availability, channelId);
    }

    public async Task<HostCachedRates?> ReadRatesAsync(string channelId)
    {
        await SweepAsync();
        return await _store.GetAsync<HostCachedRates>(HostCollections.Rates, channelId);
    }

    public async Task<(HostQuoteResult? Result, string? Error)> QuoteAsync(HostTokenRecord token, HostQuoteQuery query)
    {
        var channelId = token.ChannelId;
        if (string.IsNullOrWhiteSpace(channelId))
            return (null, "channel-required");
        var hotelId = string.IsNullOrWhiteSpace(token.HotelId) ? "hotel" : token.HotelId;
        var built = HostQuote.Build(
            channelId,
            query,
            await ReadAvailabilityAsync(channelId),
            await ReadRatesAsync(channelId),
            HotelOnline(hotelId),
            DateTimeOffset.UtcNow);
        if (built.Error is not null || built.Result is null)
            return built;
        return await _website.FilterQuoteAsync(token, built.Result);
    }

    public bool AllowWebForm(string tokenId, string ip)
    {
        var key = tokenId + "/" + ip;
        var now = DateTimeOffset.UtcNow;
        var window = _rates.GetOrAdd(key, _ => new RateWindow());
        lock (window)
        {
            window.Hits.RemoveAll(hit => hit <= now.AddMinutes(-1));
            if (window.Hits.Count >= _options.WebFormLimitPerMinute)
                return false;
            window.Hits.Add(now);
            return true;
        }
    }

    public async Task<HostIncomingHandoff> SubmitIncomingAsync(string hotelId, ChannelHostRequestPayload incoming)
    {
        await SweepAsync();
        var channelId = incoming.ChannelId?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(channelId))
            return new HostIncomingHandoff { Status = 400, Error = "channel-required" };
        incoming.Event = ChannelReservationRules.NormalizeEvent(incoming.Event);
        if (incoming.Event != ChannelLimits.EventCancelled
            || !string.IsNullOrWhiteSpace(incoming.Arrival)
            || !string.IsNullOrWhiteSpace(incoming.Departure))
        {
            if (!ChannelReservationRules.TryStay(incoming.Arrival, incoming.Departure, out _, out _, out var dateError))
                return new HostIncomingHandoff { Status = 400, Error = dateError };
        }

        var requestId = string.IsNullOrWhiteSpace(incoming.RequestId) ? Guid.NewGuid().ToString("N") : incoming.RequestId.Trim();
        incoming.RequestId = requestId;
        incoming.ChannelId = channelId;
        incoming.RequestType = ChannelReservationRules.NormalizeKind(incoming.RequestType);
        if (string.IsNullOrWhiteSpace(incoming.BookingReference))
            incoming.BookingReference = requestId[..Math.Min(8, requestId.Length)];

        var existing = await FindIncomingAsync(requestId, channelId, incoming.BookingReference);
        if (existing is not null && (IsTerminal(existing.Status) || existing.Status == ChannelHostStatus.PendingAtAgent))
            return new HostIncomingHandoff { ActionTaken = true, Status = 200, Delivery = existing };

        var hotel = string.IsNullOrWhiteSpace(hotelId) ? "hotel" : hotelId.Trim();
        if (HotelOnline(hotel))
        {
            var delivery = existing ?? DeliveryFrom(incoming, ChannelHostStatus.Forwarded, null);
            delivery.RequestId = requestId;
            delivery.Status = ChannelHostStatus.Forwarded;
            await _store.SaveAsync(HostCollections.Deliveries, delivery.RequestId, delivery);
            var waiter = new TaskCompletionSource<ChannelHostActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters[requestId] = waiter;
            await SendToHotelAsync(hotel, ChannelHostEvents.ReservationRequested, incoming);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.OnlineWaitSeconds));
            try
            {
                using var _ = timeout.Token.Register(() => waiter.TrySetCanceled(timeout.Token));
                await waiter.Task;
                var done = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, requestId);
                var acted = done is not null && IsTerminal(done.Status);
                return new HostIncomingHandoff { ActionTaken = acted, Status = acted ? 200 : 202, Delivery = done, Error = acted ? null : "forwarded" };
            }
            catch (OperationCanceledException)
            {
                var waiting = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, requestId);
                return new HostIncomingHandoff { ActionTaken = false, Status = 202, Delivery = waiting, Error = "forwarded" };
            }
            finally
            {
                _waiters.TryRemove(requestId, out _);
            }
        }

        if (string.Equals(incoming.RequestType, ChannelLimits.KindBooking, StringComparison.OrdinalIgnoreCase))
            return new HostIncomingHandoff { Status = 503, Error = ChannelHostStatus.HotelOffline };

        var keys = await _store.GetAsync<HostHotelRecord>(HostCollections.Hotels, hotel);
        if (keys is null || string.IsNullOrWhiteSpace(keys.PublicKeyPem))
            return new HostIncomingHandoff { Status = 503, Error = "hotel-key-missing" };

        var expires = DateTimeOffset.UtcNow.Add(_options.PendingLifetime);
        var pending = new HostPendingRecord
        {
            RequestId = requestId,
            ChannelId = channelId,
            BookingReference = incoming.BookingReference,
            ArrivalDate = incoming.Arrival,
            DepartureDate = incoming.Departure,
            Status = ChannelHostStatus.PendingAtAgent,
            ExpiresAtUtc = expires,
            Encrypted = ChannelHostCrypto.Encrypt(keys.PublicKeyPem, incoming)
        };
        await _store.SaveAsync(HostCollections.Pending, pending.RequestId, pending);
        var offline = DeliveryFrom(incoming, ChannelHostStatus.PendingAtAgent, expires);
        await _store.SaveAsync(HostCollections.Deliveries, offline.RequestId, offline);
        return new HostIncomingHandoff { ActionTaken = true, Status = 202, Delivery = offline, Error = ChannelHostStatus.PendingAtAgent };
    }

    private async Task<HostDeliveryRecord?> FindIncomingAsync(string requestId, string channelId, string bookingReference)
    {
        var byId = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, requestId);
        if (byId is not null)
            return byId;
        foreach (var row in await _store.ListAsync<HostDeliveryRecord>(HostCollections.Deliveries))
        {
            if (string.Equals(row.RequestId, requestId, StringComparison.OrdinalIgnoreCase))
                return row;
            if (string.Equals(row.ChannelId, channelId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.BookingReference, bookingReference, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.RequestId, requestId, StringComparison.OrdinalIgnoreCase))
                return row;
        }
        return null;
    }

    public async Task<(HostDeliveryRecord? Delivery, ChannelHostActionResult? Result, int Status, string? Error)> SubmitAsync(
        HostTokenRecord token,
        ChannelHostRequestPayload incoming)
    {
        await SweepAsync();
        var channelId = string.IsNullOrWhiteSpace(incoming.ChannelId) ? token.ChannelId : incoming.ChannelId.Trim();
        if (string.IsNullOrWhiteSpace(channelId))
            return (null, null, 400, "channel-required");
        if (!string.IsNullOrWhiteSpace(token.ChannelId)
            && !string.Equals(token.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
            return (null, null, 403, "channel-scope");

        if (!ChannelReservationRules.TryStay(incoming.Arrival, incoming.Departure, out _, out _, out var dateError))
            return (null, null, 400, dateError);

        var requestId = string.IsNullOrWhiteSpace(incoming.RequestId) ? Guid.NewGuid().ToString("N") : incoming.RequestId.Trim();
        var existing = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, requestId);
        if (existing is not null && IsTerminal(existing.Status))
            return (existing, ResultFrom(existing), 200, null);

        incoming.RequestId = requestId;
        incoming.ChannelId = channelId;
        incoming.RequestType = ChannelReservationRules.NormalizeKind(incoming.RequestType);
        if (string.IsNullOrWhiteSpace(incoming.BookingReference))
            incoming.BookingReference = requestId[..Math.Min(8, requestId.Length)];

        if (!HasCachedRoom(await ReadAvailabilityAsync(channelId), incoming))
            return (null, null, 409, "unavailable");

        var hotelId = string.IsNullOrWhiteSpace(token.HotelId) ? "hotel" : token.HotelId;
        if (HotelOnline(hotelId))
        {
            var delivery = DeliveryFrom(incoming, ChannelHostStatus.Forwarded, null);
            await _store.SaveAsync(HostCollections.Deliveries, delivery.RequestId, delivery);
            var waiter = new TaskCompletionSource<ChannelHostActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters[requestId] = waiter;
            await SendToHotelAsync(hotelId, ChannelHostEvents.ReservationRequested, incoming);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.OnlineWaitSeconds));
            try
            {
                using var _ = timeout.Token.Register(() => waiter.TrySetCanceled(timeout.Token));
                var result = await waiter.Task;
                var done = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, requestId);
                return (done, result, 200, null);
            }
            catch (OperationCanceledException)
            {
                var waiting = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, requestId);
                return (waiting, null, 202, "forwarded");
            }
            finally
            {
                _waiters.TryRemove(requestId, out _);
            }
        }

        if (string.Equals(incoming.RequestType, ChannelLimits.KindBooking, StringComparison.OrdinalIgnoreCase))
            return (null, null, 503, ChannelHostStatus.HotelOffline);

        var hotel = await _store.GetAsync<HostHotelRecord>(HostCollections.Hotels, hotelId);
        if (hotel is null || string.IsNullOrWhiteSpace(hotel.PublicKeyPem))
            return (null, null, 503, "hotel-key-missing");

        var expires = DateTimeOffset.UtcNow.Add(_options.PendingLifetime);
        var pending = new HostPendingRecord
        {
            RequestId = requestId,
            ChannelId = channelId,
            BookingReference = incoming.BookingReference,
            ArrivalDate = incoming.Arrival,
            DepartureDate = incoming.Departure,
            Status = ChannelHostStatus.PendingAtAgent,
            ExpiresAtUtc = expires,
            Encrypted = ChannelHostCrypto.Encrypt(hotel.PublicKeyPem, incoming)
        };
        await _store.SaveAsync(HostCollections.Pending, pending.RequestId, pending);
        var offline = DeliveryFrom(incoming, ChannelHostStatus.PendingAtAgent, expires);
        await _store.SaveAsync(HostCollections.Deliveries, offline.RequestId, offline);
        return (offline, null, 202, ChannelHostStatus.PendingAtAgent);
    }

    public async Task ApplyActionAsync(ChannelHostActionResult result)
    {
        if (string.IsNullOrWhiteSpace(result.RequestId) || string.IsNullOrWhiteSpace(result.Status))
            return;
        if (!IsTerminal(result.Status))
            return;

        var delivery = await _store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, result.RequestId)
            ?? new HostDeliveryRecord { RequestId = result.RequestId, CreatedAtUtc = DateTimeOffset.UtcNow };
        delivery.Status = result.Status;
        delivery.ConfirmationCode = result.ConfirmationCode;
        delivery.BookingId = result.BookingId;
        if (!string.IsNullOrWhiteSpace(result.BookingReference))
            delivery.BookingReference = result.BookingReference;
        if (!string.IsNullOrWhiteSpace(result.Arrival))
            delivery.ArrivalDate = result.Arrival;
        if (!string.IsNullOrWhiteSpace(result.Departure))
            delivery.DepartureDate = result.Departure;
        delivery.CompletedAtUtc = DateTimeOffset.UtcNow;
        await _store.SaveAsync(HostCollections.Deliveries, delivery.RequestId, delivery);
        await _store.DeleteAsync(HostCollections.Pending, delivery.RequestId);

        if (_waiters.TryGetValue(result.RequestId, out var waiter))
            waiter.TrySetResult(result);
    }

    public async Task AttachHotelAsync(string hotelId, WebSocket socket, CancellationToken cancellationToken)
    {
        var session = new HotelSocket(socket);
        if (_hotels.TryRemove(hotelId, out var previous))
            await previous.CloseAsync();
        _hotels[hotelId] = session;
        await PushPendingAsync(hotelId, cancellationToken);
        await PublishBookingStateAsync(hotelId);
        await PublishGoogleStateAsync(hotelId);

        var buffer = new byte[64 * 1024];
        var pending = new MemoryStream();
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                var received = await socket.ReceiveAsync(buffer, cancellationToken);
                if (received.MessageType == WebSocketMessageType.Close)
                    break;
                pending.Write(buffer, 0, received.Count);
                if (!received.EndOfMessage)
                    continue;
                var json = Encoding.UTF8.GetString(pending.ToArray());
                pending.SetLength(0);
                await HandleHotelMessageAsync(hotelId, json);
            }
        }
        finally
        {
            _hotels.TryRemove(hotelId, out _);
        }
    }

    public async Task HandleHotelMessageAsync(string hotelId, string json)
    {
        var envelope = ChannelHostJson.Deserialize(json);
        if (envelope is null)
            return;

        if (string.Equals(envelope.Type, ChannelHostEvents.Heartbeat, StringComparison.OrdinalIgnoreCase))
        {
            await SendToHotelAsync(hotelId, ChannelHostEvents.Heartbeat, new { ok = true });
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.AvailabilityPublished, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelHostAvailabilityPublish>(envelope);
            if (payload is not null)
                await PublishAvailabilityAsync(payload);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.RatesPublished, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelHostRatesPublish>(envelope);
            if (payload is not null)
                await PublishRatesAsync(payload);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.BookingMappingPublished, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelBookingMapping>(envelope);
            if (payload is not null)
            {
                await PublishBookingMappingAsync(hotelId, payload);
                await PublishBookingStateAsync(hotelId);
            }
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.GoogleMappingPublished, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelGoogleMapping>(envelope);
            if (payload is not null)
            {
                await PublishGoogleMappingAsync(hotelId, payload);
                await PublishGoogleStateAsync(hotelId);
            }
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.ExpediaMappingPublished, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelExpediaMapping>(envelope);
            if (payload is not null)
            {
                await PublishExpediaMappingAsync(hotelId, payload);
                await PublishExpediaStateAsync(hotelId);
            }
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.AirbnbMappingPublished, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelAirbnbMapping>(envelope);
            if (payload is not null)
            {
                await PublishAirbnbMappingAsync(hotelId, payload);
                await PublishAirbnbStateAsync(hotelId);
            }
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.BookingReportRequested, StringComparison.OrdinalIgnoreCase))
        {
            var payload = ChannelHostJson.Payload<ChannelHostBookingReport>(envelope);
            if (payload is null)
                return;
            var (result, _, error) = await _booking.ReportAsync(hotelId, payload);
            await SendToHotelAsync(hotelId, ChannelHostEvents.BookingReportProcessed, new ChannelHostBookingReportResult
            {
                Id = payload.Id,
                Status = result is { DryRun: true }
                    ? ChannelLimits.ReportDryRun
                    : result is { Accepted: true }
                        ? ChannelLimits.ReportSent
                        : ChannelLimits.ReportFailed,
                Error = error ?? result?.Error
            });
            await PublishBookingStateAsync(hotelId);
            return;
        }

        if (string.Equals(envelope.Type, ChannelHostEvents.ReservationProcessed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(envelope.Type, ChannelHostEvents.PendingAcked, StringComparison.OrdinalIgnoreCase))
        {
            var result = ChannelHostJson.Payload<ChannelHostActionResult>(envelope);
            if (result is not null)
                await ApplyActionAsync(result);
        }
    }

    private async Task PushPendingAsync(string hotelId, CancellationToken cancellationToken)
    {
        await SweepAsync();
        foreach (var pending in await _store.ListAsync<HostPendingRecord>(HostCollections.Pending))
        {
            if (pending.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                continue;
            var pickup = new ChannelHostPendingPickup
            {
                RequestId = pending.RequestId,
                ChannelId = pending.ChannelId,
                BookingReference = pending.BookingReference,
                ArrivalDate = pending.ArrivalDate,
                DepartureDate = pending.DepartureDate,
                Status = pending.Status,
                ExpiresAtUtc = pending.ExpiresAtUtc,
                Encrypted = pending.Encrypted
            };
            await SendToHotelAsync(hotelId, ChannelHostEvents.PendingPickup, pickup, cancellationToken);
        }
    }

    private async Task SendToHotelAsync(string hotelId, string type, object payload, CancellationToken cancellationToken = default)
    {
        if (!_hotels.TryGetValue(hotelId, out var session) || session.Socket.State != WebSocketState.Open)
            return;
        var json = ChannelHostJson.Serialize(ChannelHostJson.Envelope(type, payload));
        var bytes = Encoding.UTF8.GetBytes(json);
        await session.SendAsync(bytes, cancellationToken);
    }

    private static bool HasCachedRoom(HostCachedAvailability? cache, ChannelHostRequestPayload incoming)
    {
        if (cache?.Snapshot.Sets is null || cache.Snapshot.Sets.Count == 0)
            return true;
        if (!ChannelReservationRules.TryStay(incoming.Arrival, incoming.Departure, out var arrival, out var departure, out _))
            return false;

        foreach (var set in cache.Snapshot.Sets)
        {
            if (set.Closed)
                continue;
            foreach (var offer in set.Offers)
            {
                if (!string.IsNullOrWhiteSpace(incoming.OfferId)
                    && !string.Equals(offer.OfferId, incoming.OfferId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var nights = offer.Nights
                    .Where(night => DateOnly.TryParse(night.Date, out var day) && day >= arrival && day < departure)
                    .ToList();
                if (nights.Count == 0)
                    continue;
                if (nights.All(night => night.Published > 0))
                    return true;
            }
        }

        return false;
    }

    private static HostDeliveryRecord DeliveryFrom(ChannelHostRequestPayload incoming, string status, DateTimeOffset? expires)
        => new()
        {
            RequestId = incoming.RequestId,
            ChannelId = incoming.ChannelId,
            BookingReference = incoming.BookingReference,
            ArrivalDate = incoming.Arrival,
            DepartureDate = incoming.Departure,
            RequestType = incoming.RequestType,
            Status = status,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = expires
        };

    private static ChannelHostActionResult ResultFrom(HostDeliveryRecord delivery) => new()
    {
        RequestId = delivery.RequestId,
        Status = delivery.Status,
        ConfirmationCode = delivery.ConfirmationCode,
        BookingReference = delivery.BookingReference,
        Arrival = delivery.ArrivalDate,
        Departure = delivery.DepartureDate,
        BookingId = delivery.BookingId
    };

    private static bool IsTerminal(string status)
        => status is ChannelHostStatus.Confirmed
            or ChannelHostStatus.IncomingWaitingApproval
            or ChannelHostStatus.ConflictWaitingList
            or ChannelHostStatus.Declined
            or ChannelHostStatus.Cancelled;

    private static bool Past(string? to, DateOnly today)
        => DateOnly.TryParse(to, out var end) && end < today;

    private sealed class RateWindow
    {
        public List<DateTimeOffset> Hits { get; } = [];
    }

    private sealed class HotelSocket
    {
        private readonly SemaphoreSlim _send = new(1, 1);
        public WebSocket Socket { get; }

        public HotelSocket(WebSocket socket)
        {
            Socket = socket;
        }

        public async Task SendAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            await _send.WaitAsync(cancellationToken);
            try
            {
                if (Socket.State == WebSocketState.Open)
                    await Socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
            }
            finally
            {
                _send.Release();
            }
        }

        public async Task CloseAsync()
        {
            try
            {
                if (Socket.State == WebSocketState.Open)
                    await Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "replaced", CancellationToken.None);
            }
            catch (Exception)
            {
            }
        }
    }
}
