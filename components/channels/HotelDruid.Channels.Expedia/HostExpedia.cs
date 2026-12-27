using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Expedia ARI connector. Configuration and delivery state stay in HostFileStore
/// JSON files. lastPushedHash advances only after Expedia accepts, or after a
/// dry-run records the payload hash.
/// </summary>
public sealed class HostExpedia
{
    public const string DefaultBaseUrl = "https://services.expediapartnercentral.com";
    public const string ClientName = "expedia-ari";
    public const int DefaultHorizonDays = ChannelHorizonStandards.DefaultDays;

    private readonly HostFileStore _store;
    private readonly IHttpClientFactory _http;
    private readonly HostOptions _options;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public HostExpedia(HostFileStore store, IHttpClientFactory http, HostOptions options)
    {
        _store = store;
        _http = http;
        _options = options;
    }

    public async Task<HostExpediaView?> ReadAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var target = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, id)
            ?? new HostExpediaState { HotelId = id, ChannelId = target.ChannelId };
        return new HostExpediaView { Target = target, State = state };
    }

    public async Task<(HostExpediaView? View, string? Error)> SaveAsync(string hotelId, HostExpediaTarget incoming)
    {
        var id = HostHotelId.Normalize(hotelId);
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PropertyId))
            return (null, "property-required");
        if (incoming.Enabled && !_options.SecurePath)
            return (null, "secure-path-required");

        var target = new HostExpediaTarget
        {
            HotelId = id,
            ChannelId = incoming.ChannelId.Trim(),
            PropertyId = (incoming.PropertyId ?? "").Trim(),
            BaseUrl = string.IsNullOrWhiteSpace(incoming.BaseUrl) ? DefaultBaseUrl : incoming.BaseUrl.Trim().TrimEnd('/'),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = HostChannelOffers.CopyMap(incoming.RoomTypeMap),
            RatePlanMap = HostChannelOffers.CopyMap(incoming.RatePlanMap),
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun
        };
        await _store.SaveAsync(HostCollections.Expedia, id, target);
        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, id)
            ?? new HostExpediaState { HotelId = id, ChannelId = target.ChannelId };
        state.ChannelId = target.ChannelId;
        await _store.SaveAsync(HostCollections.ExpediaState, id, state);
        return (new HostExpediaView { Target = target, State = state }, null);
    }

    public async Task<bool> DeleteAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var existing = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, id);
        if (existing is null)
            return false;
        await _store.DeleteAsync(HostCollections.Expedia, id);
        await _store.DeleteAsync(HostCollections.ExpediaState, id);
        return true;
    }

    public async Task OnChannelPublishedAsync(string channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return;
        foreach (var target in await _store.ListAsync<HostExpediaTarget>(HostCollections.Expedia))
        {
            if (!target.Enabled)
                continue;
            if (!string.Equals(target.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            await PushAsync(target.HotelId, force: false);
        }
    }

    public async Task<(HostExpediaPushResult? Result, int Status, string? Error)> PushAsync(string hotelId, bool force)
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

    public ChannelHostRequestPayload ToIncoming(HostExpediaTarget target, HostExpediaReservation reservation)
        => new()
        {
            RequestId = "expedia-" + target.ChannelId + "-" + reservation.BookingReference + "-" + reservation.Event,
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

    private async Task<(HostExpediaPushResult? Result, int Status, string? Error)> PushCoreAsync(string hotelId, bool force)
    {
        var target = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, hotelId);
        if (target is null)
            return (null, 404, "expedia-target-missing");
        if (!target.Enabled && !force)
            return (null, 409, "expedia-disabled");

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

        IReadOnlyList<HostExpediaMessage> messages;
        try
        {
            messages = HostExpediaXml.BuildAll(target, availability, rates, now);
        }
        catch (Exception ex)
        {
            return await FailAsync(target, 500, "xml-build-failed:" + ex.Message);
        }

        foreach (var message in messages)
        {
            if (!HostExpediaXml.TryValidate(message.Xml, out var invalid))
                return await FailAsync(target, 500, invalid ?? "xml-invalid");
        }

        var hash = HostExpediaXml.PayloadHash(messages);
        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, hotelId)
            ?? new HostExpediaState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = now;
        state.LastPayloadHash = hash;
        state.ChannelId = target.ChannelId;

        if (!force && string.Equals(state.LastPushedHash, hash, StringComparison.OrdinalIgnoreCase))
        {
            await _store.SaveAsync(HostCollections.ExpediaState, hotelId, state);
            return (new HostExpediaPushResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                Skipped = true,
                Hash = hash,
                Messages = messages.Count,
                State = state
            }, 200, null);
        }

        if (target.DryRun)
        {
            state.LastDryRun = true;
            state.LastError = null;
            state.LastPushedHash = hash;
            state.LastSuccessUtc = DateTimeOffset.UtcNow;
            await _store.SaveAsync(HostCollections.ExpediaState, hotelId, state);
            return (new HostExpediaPushResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                DryRun = true,
                Accepted = true,
                Hash = hash,
                Messages = messages.Count,
                State = state
            }, 200, null);
        }

        var client = _http.CreateClient(ClientName);
        foreach (var message in messages)
        {
            var url = target.BaseUrl.TrimEnd('/') + message.Path;
            using var content = new StringContent(message.Xml, Encoding.UTF8, "application/xml");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(url, content);
            }
            catch (Exception ex)
            {
                return await FailAsync(target, 502, "expedia-unreachable:" + ex.Message, hash, messages.Count);
            }

            var body = await response.Content.ReadAsStringAsync();
            var (accepted, error) = HostExpediaXml.ReadResponse((int)response.StatusCode, body);
            if (!accepted)
                return await FailAsync(target, 502, error ?? "expedia-rejected", hash, messages.Count);
        }

        state.LastPushedHash = hash;
        state.LastSuccessUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = null;
        state.LastError = null;
        state.LastDryRun = false;
        await _store.SaveAsync(HostCollections.ExpediaState, hotelId, state);
        return (new HostExpediaPushResult
        {
            HotelId = hotelId,
            ChannelId = target.ChannelId,
            Accepted = true,
            Hash = hash,
            Messages = messages.Count,
            State = state
        }, 200, null);
    }

    private async Task<(HostExpediaPushResult? Result, int Status, string? Error)> FailAsync(
        HostExpediaTarget target,
        int status,
        string error,
        string? hash = null,
        int messages = 0)
    {
        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, target.HotelId)
            ?? new HostExpediaState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = state.LastAttemptUtc;
        state.LastError = error;
        if (!string.IsNullOrWhiteSpace(hash))
            state.LastPayloadHash = hash;
        await _store.SaveAsync(HostCollections.ExpediaState, target.HotelId, state);
        return (new HostExpediaPushResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Hash = hash,
            Error = error,
            Messages = messages,
            State = state
        }, status, error);
    }
}
