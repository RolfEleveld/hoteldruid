using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Airbnb calendar connector. Configuration and delivery state stay in
/// HostFileStore JSON files. lastPushedHash advances only after Airbnb accepts.
/// Reservation acknowledgments are sent only after the hotel or the encrypted
/// queue acted. The access token stays in environment or host config.
/// </summary>
public sealed class HostAirbnb
{
    public const string DefaultBaseUrl = "https://api.airbnb.com";
    public const string ClientName = "airbnb-ari";
    public const int DefaultHorizonDays = ChannelHorizonStandards.DefaultDays;
    public const string CalendarPath = "/v2/calendar";
    public const string ReservationsPath = "/v2/reservations";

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

    public async Task<ChannelAirbnbDeliveryState?> DeliveryStateAsync(string hotelId)
    {
        var view = await ReadAsync(hotelId);
        if (view is null)
            return null;
        return new ChannelAirbnbDeliveryState
        {
            ChannelId = view.Target.ChannelId,
            LastSuccessUtc = view.State.LastSuccessUtc,
            LastAttemptUtc = view.State.LastAttemptUtc,
            LastFailureUtc = view.State.LastFailureUtc,
            LastError = view.State.LastError,
            LastDryRun = view.State.LastDryRun,
            LastPollUtc = view.State.LastPollUtc,
            LastPollSuccessUtc = view.State.LastPollSuccessUtc,
            LastPollError = view.State.LastPollError,
            LastPollCount = view.State.LastPollCount
        };
    }

    public async Task<HostAirbnbView?> ReadAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var target = await _store.GetAsync<HostAirbnbTarget>(HostCollections.Airbnb, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, id)
            ?? new HostAirbnbState { HotelId = id, ChannelId = target.ChannelId };
        return View(target, state);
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
            ClientId = First(incoming.ClientId, _options.AirbnbClientId),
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
        return (View(target, state), null);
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

    public async Task<(HostAirbnbPreview? Preview, string? Error)> PreviewAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var built = await BuildCalendarAsync(id);
        if (built.Error is not null)
            return (null, built.Error);
        return (new HostAirbnbPreview
        {
            HotelId = id,
            ChannelId = built.Target!.ChannelId,
            Hash = HostAirbnbJson.PayloadHash(built.Calendar!),
            Calendar = built.Calendar!
        }, null);
    }

    public async Task PollEnabledAsync(Func<HostAirbnbTarget, HostAirbnbReservation, Task<HostIncomingHandoff>> handoff)
    {
        foreach (var target in await _store.ListAsync<HostAirbnbTarget>(HostCollections.Airbnb))
        {
            if (!target.Enabled)
                continue;
            await PollAsync(target.HotelId, handoff);
        }
    }

    public async Task<(HostAirbnbPollResult? Result, int Status, string? Error)> PollAsync(
        string hotelId,
        Func<HostAirbnbTarget, HostAirbnbReservation, Task<HostIncomingHandoff>> handoff)
    {
        var id = HostHotelId.Normalize(hotelId);
        var gate = _gates.GetOrAdd("poll:" + id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            return await PollCoreAsync(id, handoff);
        }
        finally
        {
            gate.Release();
        }
    }

    public ChannelHostRequestPayload ToIncoming(HostAirbnbTarget target, HostAirbnbReservation reservation)
        => new()
        {
            RequestId = RequestId(target.ChannelId, reservation.BookingReference, reservation.Event),
            ChannelId = target.ChannelId,
            BookingReference = reservation.BookingReference,
            Event = ChannelReservationRules.NormalizeEvent(reservation.Event),
            Arrival = reservation.Arrival,
            Departure = reservation.Departure,
            Guests = reservation.Guests < 1 ? 1 : reservation.Guests,
            OfferId = reservation.OfferId,
            RoomTypeId = reservation.RoomTypeId,
            LastName = reservation.GuestName,
            FirstName = reservation.FirstName,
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

        var built = await BuildCalendarAsync(hotelId);
        if (built.Error is not null)
            return await FailAsync(target, built.Status, built.Error);

        var calendar = built.Calendar!;
        var hash = HostAirbnbJson.PayloadHash(calendar);
        var now = DateTimeOffset.UtcNow;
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

        if (!CredentialsReady(target))
            return await FailAsync(target, 409, "airbnb-credentials-missing", hash);

        var client = _http.CreateClient(ClientName);
        var posted = await SendAsync(client, target, HttpMethod.Post, target.BaseUrl.TrimEnd('/') + CalendarPath, HostAirbnbJson.Serialize(calendar));
        if (!posted.Accepted)
            return await FailAsync(target, 502, posted.Error ?? "airbnb-rejected", hash);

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

    private async Task<(HostAirbnbPollResult? Result, int Status, string? Error)> PollCoreAsync(
        string hotelId,
        Func<HostAirbnbTarget, HostAirbnbReservation, Task<HostIncomingHandoff>> handoff)
    {
        var target = await _store.GetAsync<HostAirbnbTarget>(HostCollections.Airbnb, hotelId);
        if (target is null)
            return (null, 404, "airbnb-target-missing");
        if (!target.Enabled)
            return (null, 409, "airbnb-disabled");

        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, hotelId)
            ?? new HostAirbnbState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastPollUtc = DateTimeOffset.UtcNow;
        state.ChannelId = target.ChannelId;

        if (target.DryRun)
        {
            state.LastPollError = null;
            await _store.SaveAsync(HostCollections.AirbnbState, hotelId, state);
            return (new HostAirbnbPollResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                DryRun = true,
                State = state
            }, 200, null);
        }

        if (!CredentialsReady(target))
            return await FailPollAsync(target, 409, "airbnb-credentials-missing");

        var client = _http.CreateClient(ClientName);
        var url = target.BaseUrl.TrimEnd('/') + ReservationsPath + "?listing_id=" + Uri.EscapeDataString(target.ListingId);
        var posted = await SendAsync(client, target, HttpMethod.Get, url, null);
        if (!posted.Accepted)
            return await FailPollAsync(target, 502, posted.Error ?? "airbnb-poll-failed");

        IReadOnlyList<HostAirbnbReservation> retrieved;
        try
        {
            retrieved = HostAirbnbJson.ParseReservations(posted.Body ?? "", target);
        }
        catch (Exception ex)
        {
            return await FailPollAsync(target, 502, "json-invalid:" + ex.Message);
        }

        var handed = 0;
        var acked = 0;
        var skipped = 0;
        foreach (var reservation in retrieved)
        {
            var recordId = RecordId(target.ChannelId, reservation.BookingReference, reservation.Event);
            var stored = await _store.GetAsync<HostAirbnbReservationRecord>(HostCollections.AirbnbReservations, recordId);
            if (stored is { HandedOff: true, Acknowledged: true })
            {
                skipped++;
                continue;
            }

            HostIncomingHandoff result;
            if (stored is { HandedOff: true })
            {
                result = new HostIncomingHandoff { ActionTaken = true, Status = 200 };
            }
            else
            {
                result = await handoff(target, reservation);
                if (!result.ActionTaken)
                    continue;
                await _store.SaveAsync(HostCollections.AirbnbReservations, recordId, new HostAirbnbReservationRecord
                {
                    Id = recordId,
                    HotelId = target.HotelId,
                    ChannelId = target.ChannelId,
                    BookingReference = reservation.BookingReference,
                    Event = reservation.Event,
                    RequestId = result.Delivery?.RequestId ?? "",
                    Arrival = reservation.Arrival,
                    Departure = reservation.Departure,
                    Status = result.Delivery?.Status ?? "",
                    HandedOff = true,
                    Acknowledged = false,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                });
                handed++;
            }

            var ackUrl = target.BaseUrl.TrimEnd('/') + ReservationsPath + "/" + Uri.EscapeDataString(reservation.BookingReference) + "/confirm";
            var ack = await SendAsync(client, target, HttpMethod.Post, ackUrl, "{\"confirmation_code\":\"" + reservation.BookingReference.Replace("\"", "") + "\"}");
            if (!ack.Accepted)
                return await FailPollAsync(target, 502, ack.Error ?? "airbnb-ack-failed");

            stored = await _store.GetAsync<HostAirbnbReservationRecord>(HostCollections.AirbnbReservations, recordId)
                ?? new HostAirbnbReservationRecord { Id = recordId };
            stored.HotelId = target.HotelId;
            stored.ChannelId = target.ChannelId;
            stored.BookingReference = reservation.BookingReference;
            stored.Event = reservation.Event;
            stored.HandedOff = true;
            stored.Acknowledged = true;
            stored.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _store.SaveAsync(HostCollections.AirbnbReservations, recordId, stored);
            acked++;
        }

        state.LastPollSuccessUtc = DateTimeOffset.UtcNow;
        state.LastPollError = null;
        state.LastPollCount = retrieved.Count;
        await _store.SaveAsync(HostCollections.AirbnbState, hotelId, state);
        return (new HostAirbnbPollResult
        {
            HotelId = hotelId,
            ChannelId = target.ChannelId,
            Retrieved = retrieved.Count,
            HandedOff = handed,
            Acknowledged = acked,
            Skipped = skipped,
            State = state
        }, 200, null);
    }

    private async Task<(HostAirbnbTarget? Target, HostAirbnbCalendar? Calendar, int Status, string? Error)> BuildCalendarAsync(string hotelId)
    {
        var target = await _store.GetAsync<HostAirbnbTarget>(HostCollections.Airbnb, hotelId);
        if (target is null)
            return (null, null, 404, "airbnb-target-missing");

        var now = DateTimeOffset.UtcNow;
        var availability = await _store.GetAsync<HostCachedAvailability>(HostCollections.Availability, target.ChannelId);
        if (availability is null)
            return (target, null, 409, "availability-missing");
        if (availability.ExpiresAtUtc <= now)
            return (target, null, 409, "availability-expired");
        var rates = await _store.GetAsync<HostCachedRates>(HostCollections.Rates, target.ChannelId);
        if (rates is null)
            return (target, null, 409, "rates-missing");
        if (rates.ExpiresAtUtc <= now)
            return (target, null, 409, "rates-expired");
        if (!ChannelHorizonStandards.SnapshotCoversMinimum(availability.From, availability.To))
            return (target, null, 409, "horizon-short");

        try
        {
            return (target, HostAirbnbJson.Build(target, availability, rates), 200, null);
        }
        catch (Exception ex)
        {
            return (target, null, 500, "calendar-build-failed:" + ex.Message);
        }
    }

    private async Task<(bool Accepted, string? Error, string? Body)> SendAsync(
        HttpClient client,
        HostAirbnbTarget target,
        HttpMethod method,
        string url,
        string? json)
    {
        using var request = new HttpRequestMessage(method, url);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AirbnbToken);
        var clientId = ClientId(target);
        if (!string.IsNullOrWhiteSpace(clientId))
            request.Headers.TryAddWithoutValidation("X-Airbnb-API-Key", clientId);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request);
        }
        catch (Exception ex)
        {
            return (false, "airbnb-unreachable:" + ex.Message, null);
        }

        var body = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? (true, null, body) : (false, "http-" + (int)response.StatusCode, body);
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

    private async Task<(HostAirbnbPollResult? Result, int Status, string? Error)> FailPollAsync(
        HostAirbnbTarget target,
        int status,
        string error)
    {
        var state = await _store.GetAsync<HostAirbnbState>(HostCollections.AirbnbState, target.HotelId)
            ?? new HostAirbnbState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastPollUtc = DateTimeOffset.UtcNow;
        state.LastPollError = error;
        await _store.SaveAsync(HostCollections.AirbnbState, target.HotelId, state);
        return (new HostAirbnbPollResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Error = error,
            State = state
        }, status, error);
    }

    private HostAirbnbView View(HostAirbnbTarget target, HostAirbnbState state)
        => new()
        {
            Target = target,
            State = state,
            CredentialsConfigured = CredentialsReady(target)
        };

    private bool CredentialsReady(HostAirbnbTarget target)
        => !string.IsNullOrWhiteSpace(ClientId(target)) && !string.IsNullOrWhiteSpace(_options.AirbnbToken);

    private string ClientId(HostAirbnbTarget target)
        => First(target.ClientId, _options.AirbnbClientId);

    public static string RecordId(string channelId, string bookingReference, string eventName)
    {
        var raw = (channelId + "_" + bookingReference + "_" + eventName).Trim();
        var chars = raw.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
        var id = new string(chars);
        return string.IsNullOrWhiteSpace(id) ? "airbnb" : id;
    }

    public static string RequestId(string channelId, string bookingReference, string eventName)
        => "airbnb-" + RecordId(channelId, bookingReference, eventName);

    private static string First(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }
}
