using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Airbnb calendar connector. Configuration and delivery state stay in
/// HostFileStore JSON files. lastPushedHash advances only after Airbnb accepts,
/// or after a dry-run records the payload hash.
/// </summary>
public sealed class HostAirbnb
{
    public const string DefaultBaseUrl = "https://api.airbnb.com";
    public const string ClientName = "airbnb-ari";
    public const int DefaultHorizonDays = ChannelHorizonStandards.DefaultDays;

    private readonly HostFileStore _store;
    private readonly IHttpClientFactory _http;
    private readonly HostOptions _options;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public HostAirbnb(HostFileStore store, IHttpClientFactory http, HostOptions options)
    {
        _store = store;
        _http = http;
        _options = options;
    }

    public async Task<HostAirbnbView?> ReadAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var target = await _store.GetAsync<HostAirbnbTarget>(HostCollections.Airbnb, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, id)
            ?? new HostAirbnbState { HotelId = id, ChannelId = target.ChannelId };
        return new HostAirbnbView { Target = target, State = state };
    }

    public async Task<(HostAirbnbView? View, string? Error)> SaveAsync(string hotelId, HostAirbnbTarget incoming)
    {
        var id = HostHotelId.Normalize(hotelId);
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.ListingId))
            return (null, "listing-required");
        if (incoming.Enabled && !_options.SecurePath)
            return (null, "secure-path-required");

        var target = new HostAirbnbTarget
        {
            HotelId = id,
            ChannelId = incoming.ChannelId.Trim(),
            ListingId = (incoming.ListingId ?? "").Trim(),
            BaseUrl = string.IsNullOrWhiteSpace(incoming.BaseUrl) ? DefaultBaseUrl : incoming.BaseUrl.Trim().TrimEnd('/'),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = HostChannelOffers.CopyMap(incoming.RoomTypeMap),
            RatePlanMap = HostChannelOffers.CopyMap(incoming.RatePlanMap),
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun
        };
        await _store.SaveAsync(HostCollections.Airbnb, id, target);
        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, id)
            ?? new HostAirbnbState { HotelId = id, ChannelId = target.ChannelId };
        state.ChannelId = target.ChannelId;
        await _store.SaveAsync(HostCollections.AirbnbState, id, state);
        return (new HostAirbnbView { Target = target, State = state }, null);
    }

    public async Task<bool> DeleteAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var existing = await _store.GetAsync<HostAirbnbTarget>(HostCollections.Airbnb, id);
        if (existing is null)
            return false;
        await _store.DeleteAsync(HostCollections.Airbnb, id);
        await _store.DeleteAsync(HostCollections.AirbnbState, id);
        return true;
    }

    public async Task OnChannelPublishedAsync(string channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return;
        foreach (var target in await _store.ListAsync<HostAirbnbTarget>(HostCollections.Airbnb))
        {
            if (!target.Enabled)
                continue;
            if (!string.Equals(target.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            await PushAsync(target.HotelId, force: false);
        }
    }

    public async Task<(HostAirbnbPushResult? Result, int Status, string? Error)> PushAsync(string hotelId, bool force)
    {
        var id = HostHotelId.Normalize(hotelId);
        var gate = _gates.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            return await PushCoreAsync(id, force);
        }
        finally
        {
            gate.Release();
        }
    }

    public ChannelHostRequestPayload ToIncoming(HostAirbnbTarget target, HostAirbnbReservation reservation)
        => new()
        {
            RequestId = "airbnb-" + target.ChannelId + "-" + reservation.BookingReference + "-" + reservation.Event,
            ChannelId = target.ChannelId,
            BookingReference = reservation.BookingReference,
            Event = reservation.Event,
            Arrival = reservation.Arrival,
            Departure = reservation.Departure,
            Guests = reservation.Guests < 1 ? 1 : reservation.Guests,
            OfferId = reservation.OfferId,
            RoomTypeId = reservation.RoomTypeId,
            LastName = reservation.GuestName,
            Email = reservation.GuestEmail,
            Phone = reservation.GuestPhone,
            Notes = reservation.Notes,
            RequestType = reservation.RequestType
        };

    private async Task<(HostAirbnbPushResult? Result, int Status, string? Error)> PushCoreAsync(string hotelId, bool force)
    {
        var target = await _store.GetAsync<HostAirbnbTarget>(HostCollections.Airbnb, hotelId);
        if (target is null)
            return (null, 404, "airbnb-target-missing");
        if (!target.Enabled && !force)
            return (null, 409, "airbnb-disabled");

        var now = DateTimeOffset.UtcNow;
        var availability = await _store.GetAsync<HostCachedAvailability>(HostCollections.Availability, target.ChannelId);
        if (availability is null)
            return await FailAsync(target, 409, "availability-missing");
        if (availability.ExpiresAtUtc <= now)
            return await FailAsync(target, 409, "availability-expired");
        var rates = await _store.GetAsync<HostCachedRates>(HostCollections.Rates, target.ChannelId);
        if (rates is null)
            return await FailAsync(target, 409, "rates-missing");
        if (rates.ExpiresAtUtc <= now)
            return await FailAsync(target, 409, "rates-expired");
        if (!ChannelHorizonStandards.SnapshotCoversMinimum(availability.From, availability.To))
            return await FailAsync(target, 409, "horizon-short");

        var calendar = HostAirbnbJson.Build(target, availability, rates);
        var hash = HostAirbnbJson.PayloadHash(calendar);
        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, hotelId)
            ?? new HostAirbnbState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = now;
        state.LastPayloadHash = hash;
        state.ChannelId = target.ChannelId;

        if (!force && string.Equals(state.LastPushedHash, hash, StringComparison.OrdinalIgnoreCase))
        {
            await _store.SaveAsync(HostCollections.AirbnbState, hotelId, state);
            return (new HostAirbnbPushResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                Skipped = true,
                Hash = hash,
                State = state
            }, 200, null);
        }

        if (target.DryRun)
        {
            state.LastDryRun = true;
            state.LastError = null;
            state.LastPushedHash = hash;
            state.LastSuccessUtc = DateTimeOffset.UtcNow;
            await _store.SaveAsync(HostCollections.AirbnbState, hotelId, state);
            return (new HostAirbnbPushResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                DryRun = true,
                Accepted = true,
                Hash = hash,
                State = state
            }, 200, null);
        }

        var client = _http.CreateClient(ClientName);
        using var content = new StringContent(HostAirbnbJson.Serialize(calendar), Encoding.UTF8, "application/json");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(target.BaseUrl.TrimEnd('/') + "/v2/calendar", content);
        }
        catch (Exception ex)
        {
            return await FailAsync(target, 502, "airbnb-unreachable:" + ex.Message, hash);
        }

        if (!response.IsSuccessStatusCode)
            return await FailAsync(target, 502, "airbnb-rejected", hash);

        state.LastPushedHash = hash;
        state.LastSuccessUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = null;
        state.LastError = null;
        state.LastDryRun = false;
        await _store.SaveAsync(HostCollections.AirbnbState, hotelId, state);
        return (new HostAirbnbPushResult
        {
            HotelId = hotelId,
            ChannelId = target.ChannelId,
            Accepted = true,
            Hash = hash,
            State = state
        }, 200, null);
    }

    private async Task<(HostAirbnbPushResult? Result, int Status, string? Error)> FailAsync(
        HostAirbnbTarget target,
        int status,
        string error,
        string? hash = null)
    {
        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, target.HotelId)
            ?? new HostAirbnbState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = state.LastAttemptUtc;
        state.LastError = error;
        if (!string.IsNullOrWhiteSpace(hash))
            state.LastPayloadHash = hash;
        await _store.SaveAsync(HostCollections.AirbnbState, target.HotelId, state);
        return (new HostAirbnbPushResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Hash = hash,
            Error = error,
            State = state
        }, status, error);
    }
}
