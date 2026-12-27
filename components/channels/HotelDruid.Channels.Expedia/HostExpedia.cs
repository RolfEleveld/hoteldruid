using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Expedia ARI connector. Configuration and delivery state stay in HostFileStore
/// JSON files. lastPushedHash advances only after Expedia accepts. Reservation
/// acknowledgments are sent only after the hotel or the encrypted queue acted.
/// The partner password stays in environment or host config.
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

    public async Task<ChannelExpediaDeliveryState?> DeliveryStateAsync(string hotelId)
    {
        var view = await ReadAsync(hotelId);
        if (view is null)
            return null;
        return new ChannelExpediaDeliveryState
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

    public async Task<HostExpediaView?> ReadAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var target = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, id)
            ?? new HostExpediaState { HotelId = id, ChannelId = target.ChannelId };
        return View(target, state);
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
            Username = First(incoming.Username, _options.ExpediaUsername),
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
        return (View(target, state), null);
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

    public async Task<(HostExpediaPreview? Preview, string? Error)> PreviewAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var built = await BuildMessagesAsync(id);
        if (built.Error is not null)
            return (null, built.Error);
        return (new HostExpediaPreview
        {
            HotelId = id,
            ChannelId = built.Target!.ChannelId,
            Hash = HostExpediaXml.PayloadHash(built.Messages!),
            Messages = built.Messages!.ToList()
        }, null);
    }

    public async Task PollEnabledAsync(Func<HostExpediaTarget, HostExpediaReservation, Task<HostIncomingHandoff>> handoff)
    {
        foreach (var target in await _store.ListAsync<HostExpediaTarget>(HostCollections.Expedia))
        {
            if (!target.Enabled)
                continue;
            await PollAsync(target.HotelId, handoff);
        }
    }

    public async Task<(HostExpediaPollResult? Result, int Status, string? Error)> PollAsync(
        string hotelId,
        Func<HostExpediaTarget, HostExpediaReservation, Task<HostIncomingHandoff>> handoff)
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

    public ChannelHostRequestPayload ToIncoming(HostExpediaTarget target, HostExpediaReservation reservation)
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

    private async Task<(HostExpediaPushResult? Result, int Status, string? Error)> PushCoreAsync(string hotelId, bool force)
    {
        var target = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, hotelId);
        if (target is null)
            return (null, 404, "expedia-target-missing");
        if (!target.Enabled && !force)
            return (null, 409, "expedia-disabled");

        var built = await BuildMessagesAsync(hotelId);
        if (built.Error is not null)
            return await FailAsync(target, built.Status, built.Error);

        var messages = built.Messages!;
        var hash = HostExpediaXml.PayloadHash(messages);
        var now = DateTimeOffset.UtcNow;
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

        if (!CredentialsReady(target))
            return await FailAsync(target, 409, "expedia-credentials-missing", hash, messages.Count);

        var client = _http.CreateClient(ClientName);
        foreach (var message in messages)
        {
            var posted = await PostXmlAsync(client, target, target.BaseUrl.TrimEnd('/') + message.Path, message.Xml);
            if (!posted.Accepted)
                return await FailAsync(target, 502, posted.Error ?? "expedia-rejected", hash, messages.Count);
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

    private async Task<(HostExpediaPollResult? Result, int Status, string? Error)> PollCoreAsync(
        string hotelId,
        Func<HostExpediaTarget, HostExpediaReservation, Task<HostIncomingHandoff>> handoff)
    {
        var target = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, hotelId);
        if (target is null)
            return (null, 404, "expedia-target-missing");
        if (!target.Enabled)
            return (null, 409, "expedia-disabled");

        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, hotelId)
            ?? new HostExpediaState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastPollUtc = DateTimeOffset.UtcNow;
        state.ChannelId = target.ChannelId;

        if (target.DryRun)
        {
            state.LastPollError = null;
            await _store.SaveAsync(HostCollections.ExpediaState, hotelId, state);
            return (new HostExpediaPollResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                DryRun = true,
                State = state
            }, 200, null);
        }

        if (!CredentialsReady(target))
            return await FailPollAsync(target, 409, "expedia-credentials-missing");

        var xml = HostExpediaXml.BuildRetrieve(target, DateTimeOffset.UtcNow);
        if (!HostExpediaXml.TryValidate(xml, out var invalid))
            return await FailPollAsync(target, 500, invalid ?? "xml-invalid");

        var client = _http.CreateClient(ClientName);
        var posted = await PostXmlAsync(client, target, target.BaseUrl.TrimEnd('/') + HostExpediaXml.BookingRetrievalPath, xml, inspectBody: false);
        if (!posted.Accepted)
            return await FailPollAsync(target, 502, posted.Error ?? "expedia-poll-failed");
        var (ok, error) = HostExpediaXml.ReadResponse(200, posted.Body);
        if (!ok)
            return await FailPollAsync(target, 502, error ?? "expedia-poll-failed");

        IReadOnlyList<HostExpediaReservation> retrieved;
        try
        {
            retrieved = HostExpediaXml.ParseReservations(posted.Body ?? "", target);
        }
        catch (Exception ex)
        {
            return await FailPollAsync(target, 502, "xml-invalid:" + ex.Message);
        }

        var handed = 0;
        var acked = 0;
        var skipped = 0;
        foreach (var reservation in retrieved)
        {
            var recordId = RecordId(target.ChannelId, reservation.BookingReference, reservation.Event);
            var stored = await _store.GetAsync<HostExpediaReservationRecord>(HostCollections.ExpediaReservations, recordId);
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
                await _store.SaveAsync(HostCollections.ExpediaReservations, recordId, new HostExpediaReservationRecord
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

            var ackXml = HostExpediaXml.BuildAck(target, reservation, DateTimeOffset.UtcNow);
            var ack = await PostXmlAsync(client, target, target.BaseUrl.TrimEnd('/') + HostExpediaXml.BookingConfirmPath, ackXml);
            if (!ack.Accepted)
                return await FailPollAsync(target, 502, ack.Error ?? "expedia-ack-failed");

            stored = await _store.GetAsync<HostExpediaReservationRecord>(HostCollections.ExpediaReservations, recordId)
                ?? new HostExpediaReservationRecord { Id = recordId };
            stored.HotelId = target.HotelId;
            stored.ChannelId = target.ChannelId;
            stored.BookingReference = reservation.BookingReference;
            stored.Event = reservation.Event;
            stored.HandedOff = true;
            stored.Acknowledged = true;
            stored.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _store.SaveAsync(HostCollections.ExpediaReservations, recordId, stored);
            acked++;
        }

        state.LastPollSuccessUtc = DateTimeOffset.UtcNow;
        state.LastPollError = null;
        state.LastPollCount = retrieved.Count;
        await _store.SaveAsync(HostCollections.ExpediaState, hotelId, state);
        return (new HostExpediaPollResult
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

    private async Task<(HostExpediaTarget? Target, IReadOnlyList<HostExpediaMessage>? Messages, int Status, string? Error)> BuildMessagesAsync(string hotelId)
    {
        var target = await _store.GetAsync<HostExpediaTarget>(HostCollections.Expedia, hotelId);
        if (target is null)
            return (null, null, 404, "expedia-target-missing");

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

        IReadOnlyList<HostExpediaMessage> messages;
        try
        {
            messages = HostExpediaXml.BuildAll(target, availability, rates, now);
        }
        catch (Exception ex)
        {
            return (target, null, 500, "xml-build-failed:" + ex.Message);
        }

        foreach (var message in messages)
        {
            if (!HostExpediaXml.TryValidate(message.Xml, out var invalid))
                return (target, null, 500, invalid ?? "xml-invalid");
        }

        return (target, messages, 200, null);
    }

    private async Task<(bool Accepted, string? Error, string? Body)> PostXmlAsync(
        HttpClient client,
        HostExpediaTarget target,
        string url,
        string xml,
        bool inspectBody = true)
    {
        using var content = new StringContent(xml, Encoding.UTF8, "application/xml");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        var secret = Convert.ToBase64String(Encoding.UTF8.GetBytes(Username(target) + ":" + _options.ExpediaPassword));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", secret);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request);
        }
        catch (Exception ex)
        {
            return (false, "expedia-unreachable:" + ex.Message, null);
        }

        var body = await response.Content.ReadAsStringAsync();
        if (!inspectBody)
            return response.IsSuccessStatusCode ? (true, null, body) : (false, "http-" + (int)response.StatusCode, body);
        var (accepted, error) = HostExpediaXml.ReadResponse((int)response.StatusCode, body);
        return (accepted, error, body);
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

    private async Task<(HostExpediaPollResult? Result, int Status, string? Error)> FailPollAsync(
        HostExpediaTarget target,
        int status,
        string error)
    {
        var state = await _store.GetAsync<HostExpediaState>(HostCollections.ExpediaState, target.HotelId)
            ?? new HostExpediaState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastPollUtc = DateTimeOffset.UtcNow;
        state.LastPollError = error;
        await _store.SaveAsync(HostCollections.ExpediaState, target.HotelId, state);
        return (new HostExpediaPollResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Error = error,
            State = state
        }, status, error);
    }

    private HostExpediaView View(HostExpediaTarget target, HostExpediaState state)
        => new()
        {
            Target = target,
            State = state,
            CredentialsConfigured = CredentialsReady(target)
        };

    private bool CredentialsReady(HostExpediaTarget target)
        => !string.IsNullOrWhiteSpace(Username(target)) && !string.IsNullOrWhiteSpace(_options.ExpediaPassword);

    private string Username(HostExpediaTarget target)
        => First(target.Username, _options.ExpediaUsername);

    public static string RecordId(string channelId, string bookingReference, string eventName)
    {
        var raw = (channelId + "_" + bookingReference + "_" + eventName).Trim();
        var chars = raw.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
        var id = new string(chars);
        return string.IsNullOrWhiteSpace(id) ? "expedia" : id;
    }

    public static string RequestId(string channelId, string bookingReference, string eventName)
        => "expedia-" + RecordId(channelId, bookingReference, eventName);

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
