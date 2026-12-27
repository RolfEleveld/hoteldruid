using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Booking.com Connectivity connector. Configuration and delivery state stay in
/// HostFileStore JSON files. lastPushedHash advances only after Booking.com accepts.
/// Reservation acknowledgments are sent only after the hotel or the encrypted queue acted.
/// </summary>
public sealed class HostBookingCom
{
    public const string DefaultBaseUrl = "https://supply-xml.booking.com";
    public const string DefaultSecureBaseUrl = "https://secure-supply-xml.booking.com";
    public const string ClientName = "booking-com";
    public const int DefaultHorizonDays = ChannelHorizonStandards.DefaultDays;
    public const int MinimumHorizonDays = ChannelHorizonStandards.MinimumDays;

    private readonly HostFileStore _store;
    private readonly HostOptions _options;
    private readonly IHttpClientFactory _http;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public HostBookingCom(HostFileStore store, HostOptions options, IHttpClientFactory http)
    {
        _store = store;
        _options = options;
        _http = http;
    }

    public async Task<ChannelBookingDeliveryState?> DeliveryStateAsync(string hotelId)
    {
        var view = await ReadAsync(hotelId);
        if (view is null)
            return null;
        return new ChannelBookingDeliveryState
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
            LastPollCount = view.State.LastPollCount,
            LastReportUtc = view.State.LastReportUtc,
            LastReportSuccessUtc = view.State.LastReportSuccessUtc,
            LastReportError = view.State.LastReportError,
            LastReportStatus = view.State.LastReportStatus,
            LastReportDryRun = view.State.LastReportDryRun
        };
    }

    public async Task<HostBookingView?> ReadAsync(string hotelId)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
        var target = await _store.GetAsync<HostBookingTarget>(HostCollections.Booking, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, id)
            ?? new HostBookingState { HotelId = id, ChannelId = target.ChannelId };
        target.ExchangePaymentDetails = ChannelLimits.ExchangeOtaPaymentDetails;
        target.ExchangePaymentDetailsLocked = true;
        return View(target, state);
    }

    public async Task<(HostBookingView? View, string? Error)> SaveAsync(string hotelId, HostBookingTarget incoming)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.BookingHotelId))
            return (null, "booking-hotel-required");
        if (incoming.Enabled && !_options.SecurePath)
            return (null, "secure-path-required");

        var horizon = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays);

        var target = new HostBookingTarget
        {
            HotelId = id,
            ChannelId = incoming.ChannelId.Trim(),
            BookingHotelId = string.IsNullOrWhiteSpace(incoming.BookingHotelId) ? id : incoming.BookingHotelId.Trim(),
            Username = First(incoming.Username, _options.BookingUsername),
            BaseUrl = string.IsNullOrWhiteSpace(incoming.BaseUrl) ? DefaultBaseUrl : incoming.BaseUrl.Trim().TrimEnd('/'),
            SecureBaseUrl = string.IsNullOrWhiteSpace(incoming.SecureBaseUrl) ? DefaultSecureBaseUrl : incoming.SecureBaseUrl.Trim().TrimEnd('/'),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            HorizonDays = horizon,
            RoomTypeMap = CopyMap(incoming.RoomTypeMap),
            RatePlanMap = CopyMap(incoming.RatePlanMap),
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun,
            ExchangePaymentDetails = ChannelLimits.ExchangeOtaPaymentDetails,
            ExchangePaymentDetailsLocked = true
        };
        await _store.SaveAsync(HostCollections.Booking, id, target);
        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, id)
            ?? new HostBookingState { HotelId = id, ChannelId = target.ChannelId };
        state.ChannelId = target.ChannelId;
        await _store.SaveAsync(HostCollections.BookingState, id, state);
        return (View(target, state), null);
    }

    public async Task<bool> DeleteAsync(string hotelId)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
        var existing = await _store.GetAsync<HostBookingTarget>(HostCollections.Booking, id);
        if (existing is null)
            return false;
        await _store.DeleteAsync(HostCollections.Booking, id);
        await _store.DeleteAsync(HostCollections.BookingState, id);
        return true;
    }

    public async Task OnChannelPublishedAsync(string channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return;
        foreach (var target in await _store.ListAsync<HostBookingTarget>(HostCollections.Booking))
        {
            if (!target.Enabled)
                continue;
            if (!string.Equals(target.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            await PushAsync(target.HotelId, force: false);
        }
    }

    public async Task<(HostBookingPushResult? Result, int Status, string? Error)> PushAsync(string hotelId, bool force)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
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

    public async Task<(HostBookingPreview? Preview, string? Error)> PreviewAsync(string hotelId)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
        var built = await BuildMessagesAsync(id);
        if (built.Error is not null)
            return (null, built.Error);
        return (new HostBookingPreview
        {
            HotelId = id,
            ChannelId = built.Target!.ChannelId,
            Hash = HostBookingXml.PayloadHash(built.Messages!),
            Messages = built.Messages!.ToList()
        }, null);
    }

    public async Task PollEnabledAsync(Func<HostBookingTarget, HostBookingReservation, Task<HostIncomingHandoff>> handoff)
    {
        foreach (var target in await _store.ListAsync<HostBookingTarget>(HostCollections.Booking))
        {
            if (!target.Enabled)
                continue;
            await PollAsync(target.HotelId, handoff);
        }
    }

    public async Task<(HostBookingPollResult? Result, int Status, string? Error)> PollAsync(
        string hotelId,
        Func<HostBookingTarget, HostBookingReservation, Task<HostIncomingHandoff>> handoff)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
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

    public async Task<(HostBookingReportResult? Result, int Status, string? Error)> ReportAsync(
        string hotelId,
        ChannelHostBookingReport report)
    {
        var id = HostGoogleAri.NormalizeHotelId(hotelId);
        var target = await FindTargetAsync(id, report.ChannelId);
        if (target is null)
            return (null, 404, "booking-target-missing");
        if (!target.Enabled)
            return (null, 409, "booking-disabled");
        if (string.IsNullOrWhiteSpace(report.BookingReference))
            return (null, 400, "reservation-required");

        var kind = string.IsNullOrWhiteSpace(report.Kind) ? ChannelLimits.ReportNoShow : report.Kind.Trim();
        if (string.Equals(kind, ChannelLimits.ReportInvalidCard, StringComparison.OrdinalIgnoreCase)
            && !ChannelLimits.ExchangeOtaPaymentDetails)
        {
            return (new HostBookingReportResult
            {
                HotelId = target.HotelId,
                ChannelId = target.ChannelId,
                Id = report.Id,
                Kind = kind,
                Error = "payment-details-off"
            }, 409, "payment-details-off");
        }

        string xml;
        try
        {
            xml = string.Equals(kind, ChannelLimits.ReportInvalidCard, StringComparison.OrdinalIgnoreCase)
                ? HostBookingXml.BuildInvalidCardReport(report.BookingReference)
                : HostBookingXml.BuildNoShowReport(report.BookingReference, report.RoomReservationId, report.WaivedFees);
        }
        catch (Exception ex)
        {
            return (null, 500, "xml-build-failed:" + ex.Message);
        }

        if (!HostBookingXml.TryValidate(xml, out var invalid))
            return (null, 500, invalid ?? "xml-invalid");

        if (target.DryRun)
        {
            await RecordReportAsync(target, ChannelLimits.ReportDryRun, null, dryRun: true);
            return (new HostBookingReportResult
            {
                HotelId = target.HotelId,
                ChannelId = target.ChannelId,
                Id = report.Id,
                Kind = kind,
                DryRun = true,
                Xml = xml
            }, 200, null);
        }

        if (!CredentialsReady(target))
        {
            await RecordReportAsync(target, ChannelLimits.ReportFailed, "booking-credentials-missing", dryRun: false);
            return (null, 409, "booking-credentials-missing");
        }

        var client = _http.CreateClient(ClientName);
        var posted = await PostXmlAsync(client, target, target.BaseUrl.TrimEnd('/') + HostBookingXml.ReportingPath, xml);
        if (!posted.Accepted)
        {
            await RecordReportAsync(target, ChannelLimits.ReportFailed, posted.Error ?? "booking-rejected", dryRun: false);
            return (new HostBookingReportResult
            {
                HotelId = target.HotelId,
                ChannelId = target.ChannelId,
                Id = report.Id,
                Kind = kind,
                Error = posted.Error ?? "booking-rejected",
                Xml = xml
            }, 502, posted.Error ?? "booking-rejected");
        }

        await RecordReportAsync(target, ChannelLimits.ReportSent, null, dryRun: false);
        return (new HostBookingReportResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Id = report.Id,
            Kind = kind,
            Accepted = true,
            Xml = xml
        }, 200, null);
    }

    private async Task RecordReportAsync(HostBookingTarget target, string status, string? error, bool dryRun)
    {
        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, target.HotelId)
            ?? new HostBookingState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.ChannelId = target.ChannelId;
        state.LastReportUtc = DateTimeOffset.UtcNow;
        state.LastReportStatus = status;
        state.LastReportDryRun = dryRun;
        state.LastReportError = string.IsNullOrWhiteSpace(error) ? null : error;
        if (string.Equals(status, ChannelLimits.ReportSent, StringComparison.OrdinalIgnoreCase))
            state.LastReportSuccessUtc = state.LastReportUtc;
        await _store.SaveAsync(HostCollections.BookingState, target.HotelId, state);
    }

    private async Task<HostBookingTarget?> FindTargetAsync(string hotelId, string? channelId)
    {
        var direct = await _store.GetAsync<HostBookingTarget>(HostCollections.Booking, hotelId);
        if (direct is not null)
            return direct;
        if (string.IsNullOrWhiteSpace(channelId))
            return null;
        foreach (var target in await _store.ListAsync<HostBookingTarget>(HostCollections.Booking))
        {
            if (string.Equals(target.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
                return target;
        }
        return null;
    }

    private async Task<(HostBookingPushResult? Result, int Status, string? Error)> PushCoreAsync(string hotelId, bool force)
    {
        var target = await _store.GetAsync<HostBookingTarget>(HostCollections.Booking, hotelId);
        if (target is null)
            return (null, 404, "booking-target-missing");
        if (!target.Enabled && !force)
            return (null, 409, "booking-disabled");

        var built = await BuildMessagesAsync(hotelId);
        if (built.Error is not null)
            return await FailPushAsync(target, built.Status, built.Error);

        var messages = built.Messages!;
        var hash = HostBookingXml.PayloadHash(messages);
        var now = DateTimeOffset.UtcNow;
        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, hotelId)
            ?? new HostBookingState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = now;
        state.LastPayloadHash = hash;
        state.ChannelId = target.ChannelId;

        if (!force && string.Equals(state.LastPushedHash, hash, StringComparison.OrdinalIgnoreCase))
        {
            await _store.SaveAsync(HostCollections.BookingState, hotelId, state);
            return (new HostBookingPushResult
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
            await _store.SaveAsync(HostCollections.BookingState, hotelId, state);
            return (new HostBookingPushResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                DryRun = true,
                Accepted = false,
                Hash = hash,
                Messages = messages.Count,
                State = state
            }, 200, null);
        }

        if (!CredentialsReady(target))
            return await FailPushAsync(target, 409, "booking-credentials-missing", hash, messages.Count);

        var client = _http.CreateClient(ClientName);
        foreach (var message in messages)
        {
            var posted = await PostXmlAsync(client, target, target.BaseUrl.TrimEnd('/') + message.Path, message.Xml);
            if (!posted.Accepted)
                return await FailPushAsync(target, 502, posted.Error ?? "booking-rejected", hash, messages.Count);
        }

        state.LastPushedHash = hash;
        state.LastSuccessUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = null;
        state.LastError = null;
        state.LastDryRun = false;
        await _store.SaveAsync(HostCollections.BookingState, hotelId, state);
        return (new HostBookingPushResult
        {
            HotelId = hotelId,
            ChannelId = target.ChannelId,
            Accepted = true,
            Hash = hash,
            Messages = messages.Count,
            State = state
        }, 200, null);
    }

    private async Task<(HostBookingPollResult? Result, int Status, string? Error)> PollCoreAsync(
        string hotelId,
        Func<HostBookingTarget, HostBookingReservation, Task<HostIncomingHandoff>> handoff)
    {
        var target = await _store.GetAsync<HostBookingTarget>(HostCollections.Booking, hotelId);
        if (target is null)
            return (null, 404, "booking-target-missing");
        if (!target.Enabled)
            return (null, 409, "booking-disabled");

        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, hotelId)
            ?? new HostBookingState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastPollUtc = DateTimeOffset.UtcNow;
        state.ChannelId = target.ChannelId;

        if (target.DryRun)
        {
            state.LastPollError = null;
            await _store.SaveAsync(HostCollections.BookingState, hotelId, state);
            return (new HostBookingPollResult
            {
                HotelId = hotelId,
                ChannelId = target.ChannelId,
                DryRun = true,
                State = state
            }, 200, null);
        }

        if (!CredentialsReady(target))
            return await FailPollAsync(target, 409, "booking-credentials-missing");

        var client = _http.CreateClient(ClientName);
        var now = DateTimeOffset.UtcNow;
        var retrieved = new List<HostBookingReservation>();
        foreach (var modify in new[] { false, true })
        {
            var xml = HostBookingXml.BuildRetrieve(target, now, modify);
            var path = modify ? HostBookingXml.ResModifyPath : HostBookingXml.ResNotifPath;
            var posted = await PostXmlAsync(client, target, target.SecureBaseUrl.TrimEnd('/') + path, xml, inspectBody: false);
            if (!posted.Accepted)
                return await FailPollAsync(target, 502, posted.Error ?? "booking-poll-failed");
            var (ok, error) = HostBookingXml.ReadResponse(200, posted.Body);
            if (!ok)
                return await FailPollAsync(target, 502, error ?? "booking-poll-failed");
            try
            {
                retrieved.AddRange(HostBookingXml.ParseReservations(posted.Body ?? "", target));
            }
            catch (Exception ex)
            {
                return await FailPollAsync(target, 502, "xml-invalid:" + ex.Message);
            }
        }

        var handed = 0;
        var acked = 0;
        var skipped = 0;
        foreach (var reservation in retrieved)
        {
            var recordId = RecordId(target.ChannelId, reservation.BookingReference, reservation.Event);
            var stored = await _store.GetAsync<HostBookingReservationRecord>(HostCollections.BookingReservations, recordId);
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
                await _store.SaveAsync(HostCollections.BookingReservations, recordId, new HostBookingReservationRecord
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

            var ackXml = HostBookingXml.BuildAck(target, reservation, DateTimeOffset.UtcNow);
            var ackPath = string.Equals(reservation.Event, HostBookingEvents.New, StringComparison.OrdinalIgnoreCase)
                ? HostBookingXml.ResNotifPath
                : HostBookingXml.ResModifyPath;
            var ack = await PostXmlAsync(client, target, target.SecureBaseUrl.TrimEnd('/') + ackPath, ackXml);
            if (!ack.Accepted)
                return await FailPollAsync(target, 502, ack.Error ?? "booking-ack-failed");

            stored = await _store.GetAsync<HostBookingReservationRecord>(HostCollections.BookingReservations, recordId)
                ?? new HostBookingReservationRecord { Id = recordId };
            stored.HotelId = target.HotelId;
            stored.ChannelId = target.ChannelId;
            stored.BookingReference = reservation.BookingReference;
            stored.Event = reservation.Event;
            stored.HandedOff = true;
            stored.Acknowledged = true;
            stored.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _store.SaveAsync(HostCollections.BookingReservations, recordId, stored);
            acked++;
        }

        state.LastPollSuccessUtc = DateTimeOffset.UtcNow;
        state.LastPollError = null;
        state.LastPollCount = retrieved.Count;
        await _store.SaveAsync(HostCollections.BookingState, hotelId, state);
        return (new HostBookingPollResult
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

    private async Task<(HostBookingTarget? Target, IReadOnlyList<HostBookingMessage>? Messages, int Status, string? Error)> BuildMessagesAsync(string hotelId)
    {
        var target = await _store.GetAsync<HostBookingTarget>(HostCollections.Booking, hotelId);
        if (target is null)
            return (null, null, 404, "booking-target-missing");

        var now = DateTimeOffset.UtcNow;
        var (availability, availabilityError) = await ReadLiveAvailabilityAsync(target.ChannelId, now);
        if (availabilityError is not null)
            return (target, null, 409, availabilityError);
        var (rates, ratesError) = await ReadLiveRatesAsync(target.ChannelId, now);
        if (ratesError is not null)
            return (target, null, 409, ratesError);
        if (availability is null || rates is null)
            return (target, null, 409, "snapshot-missing");
        if (!ChannelHorizonStandards.SnapshotCoversMinimum(availability.From, availability.To))
            return (target, null, 409, "horizon-short");

        IReadOnlyList<HostBookingMessage> messages;
        try
        {
            messages = HostBookingXml.BuildAll(target, availability, rates, now);
        }
        catch (Exception ex)
        {
            return (target, null, 500, "xml-build-failed:" + ex.Message);
        }

        foreach (var message in messages)
        {
            if (!HostBookingXml.TryValidate(message.Xml, out var invalid))
                return (target, null, 500, invalid ?? "xml-invalid");
        }

        return (target, messages, 200, null);
    }

    private async Task<(bool Accepted, string? Error, string? Body)> PostXmlAsync(
        HttpClient client,
        HostBookingTarget target,
        string url,
        string xml,
        bool inspectBody = true)
    {
        using var content = new StringContent(xml, Encoding.UTF8, "application/xml");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        var secret = Convert.ToBase64String(Encoding.UTF8.GetBytes(Username(target) + ":" + _options.BookingPassword));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", secret);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request);
        }
        catch (Exception ex)
        {
            return (false, "booking-unreachable:" + ex.Message, null);
        }

        var body = await response.Content.ReadAsStringAsync();
        if (!inspectBody)
        {
            if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300)
                return (false, "http-" + (int)response.StatusCode, body);
            return (true, null, body);
        }

        var (accepted, error) = HostBookingXml.ReadResponse((int)response.StatusCode, body);
        return (accepted, error, body);
    }

    private async Task<(HostBookingPushResult? Result, int Status, string? Error)> FailPushAsync(
        HostBookingTarget target,
        int status,
        string error,
        string? hash = null,
        int messages = 0)
    {
        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, target.HotelId)
            ?? new HostBookingState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = state.LastAttemptUtc;
        state.LastError = error;
        if (!string.IsNullOrWhiteSpace(hash))
            state.LastPayloadHash = hash;
        await _store.SaveAsync(HostCollections.BookingState, target.HotelId, state);
        return (new HostBookingPushResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Hash = hash,
            Error = error,
            Messages = messages,
            State = state
        }, status, error);
    }

    private async Task<(HostBookingPollResult? Result, int Status, string? Error)> FailPollAsync(
        HostBookingTarget target,
        int status,
        string error)
    {
        var state = await _store.GetAsync<HostBookingState>(HostCollections.BookingState, target.HotelId)
            ?? new HostBookingState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastPollUtc = DateTimeOffset.UtcNow;
        state.LastPollError = error;
        await _store.SaveAsync(HostCollections.BookingState, target.HotelId, state);
        return (new HostBookingPollResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Error = error,
            State = state
        }, status, error);
    }

    private async Task<(HostCachedAvailability? Cache, string? Error)> ReadLiveAvailabilityAsync(string channelId, DateTimeOffset now)
    {
        var cache = await _store.GetAsync<HostCachedAvailability>(HostCollections.Availability, channelId);
        if (cache is null)
            return (null, "availability-missing");
        if (cache.ExpiresAtUtc <= now)
            return (null, "availability-expired");
        if (DateOnly.TryParse(cache.To, out var end) && end < DateOnly.FromDateTime(DateTime.UtcNow))
            return (null, "availability-expired");
        return (cache, null);
    }

    private async Task<(HostCachedRates? Cache, string? Error)> ReadLiveRatesAsync(string channelId, DateTimeOffset now)
    {
        var cache = await _store.GetAsync<HostCachedRates>(HostCollections.Rates, channelId);
        if (cache is null)
            return (null, "rates-missing");
        if (cache.ExpiresAtUtc <= now)
            return (null, "rates-expired");
        return (cache, null);
    }

    private HostBookingView View(HostBookingTarget target, HostBookingState state)
        => new()
        {
            Target = target,
            State = state,
            CredentialsConfigured = CredentialsReady(target)
        };

    private bool CredentialsReady(HostBookingTarget target)
        => !string.IsNullOrWhiteSpace(Username(target)) && !string.IsNullOrWhiteSpace(_options.BookingPassword);

    private string Username(HostBookingTarget target)
        => First(target.Username, _options.BookingUsername);

    public static string RecordId(string channelId, string bookingReference, string eventName)
    {
        var raw = (channelId + "_" + bookingReference + "_" + eventName).Trim();
        var chars = raw.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
        var id = new string(chars);
        return string.IsNullOrWhiteSpace(id) ? "booking" : id;
    }

    public static string RequestId(string channelId, string bookingReference, string eventName)
        => "bdc-" + RecordId(channelId, bookingReference, eventName);

    private static Dictionary<string, string> CopyMap(Dictionary<string, string>? incoming)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (incoming is null)
            return map;
        foreach (var pair in incoming)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                continue;
            map[pair.Key.Trim()] = pair.Value.Trim();
        }
        return map;
    }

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
