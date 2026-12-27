using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Google Hotels ARI connector. Configuration and delivery state stay in
/// HostFileStore JSON files. lastPushedHash advances only after Google accepts.
/// </summary>
public sealed class HostGoogleAri
{
    public const string DefaultBaseUrl = "https://www.google.com";
    public const string ClientName = "google-ari";
    public const int DefaultHorizonDays = ChannelHorizonStandards.DefaultDays;
    public const int MinimumHorizonDays = ChannelHorizonStandards.MinimumDays;

    private readonly HostFileStore _store;
    private readonly IHttpClientFactory _http;
    private readonly HostOptions _options;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public HostGoogleAri(HostFileStore store, IHttpClientFactory http, HostOptions options)
    {
        _store = store;
        _http = http;
        _options = options;
    }

    public async Task<ChannelGoogleDeliveryState?> DeliveryStateAsync(string hotelId)
    {
        var view = await ReadAsync(hotelId);
        if (view is null)
            return null;
        return new ChannelGoogleDeliveryState
        {
            ChannelId = view.Target.ChannelId,
            LastSuccessUtc = view.State.LastSuccessUtc,
            LastAttemptUtc = view.State.LastAttemptUtc,
            LastFailureUtc = view.State.LastFailureUtc,
            LastError = view.State.LastError,
            LastDryRun = view.State.LastDryRun
        };
    }

    public async Task<HostGoogleAriView?> ReadAsync(string hotelId)
    {
        var id = NormalizeHotelId(hotelId);
        var target = await _store.GetAsync<HostGoogleAriTarget>(HostCollections.GoogleAri, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostGoogleAriState>(HostCollections.GoogleAriState, id)
            ?? new HostGoogleAriState { HotelId = id, ChannelId = target.ChannelId };
        return new HostGoogleAriView { Target = target, State = state };
    }

    public async Task<(HostGoogleAriView? View, string? Error)> SaveAsync(string hotelId, HostGoogleAriTarget incoming)
    {
        var id = NormalizeHotelId(hotelId);
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");
        if (string.IsNullOrWhiteSpace(incoming.GoogleHotelId) && incoming.Enabled)
            return (null, "google-hotel-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PartnerId) && string.IsNullOrWhiteSpace(incoming.AccountId))
            return (null, "partner-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.LandingPageBaseUrl))
            return (null, "landing-page-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PropertyName))
            return (null, "property-name-required");
        if (incoming.Enabled && !_options.SecurePath)
            return (null, "secure-path-required");

        var target = new HostGoogleAriTarget
        {
            HotelId = id,
            ChannelId = incoming.ChannelId.Trim(),
            PartnerId = (incoming.PartnerId ?? "").Trim(),
            AccountId = (incoming.AccountId ?? "").Trim(),
            GoogleHotelId = string.IsNullOrWhiteSpace(incoming.GoogleHotelId) ? id : incoming.GoogleHotelId.Trim(),
            BaseUrl = string.IsNullOrWhiteSpace(incoming.BaseUrl) ? DefaultBaseUrl : incoming.BaseUrl.Trim().TrimEnd('/'),
            LandingPageBaseUrl = (incoming.LandingPageBaseUrl ?? "").Trim(),
            PropertyName = (incoming.PropertyName ?? "").Trim(),
            Address = (incoming.Address ?? "").Trim(),
            City = (incoming.City ?? "").Trim(),
            CountryCode = (incoming.CountryCode ?? "").Trim(),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            Latitude = incoming.Latitude,
            Longitude = incoming.Longitude,
            Phone = (incoming.Phone ?? "").Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = HostChannelOffers.CopyMap(incoming.RoomTypeMap),
            RatePlanMap = HostChannelOffers.CopyMap(incoming.RatePlanMap),
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun
        };
        await _store.SaveAsync(HostCollections.GoogleAri, id, target);
        var state = await _store.GetAsync<HostGoogleAriState>(HostCollections.GoogleAriState, id)
            ?? new HostGoogleAriState { HotelId = id, ChannelId = target.ChannelId };
        state.ChannelId = target.ChannelId;
        await _store.SaveAsync(HostCollections.GoogleAriState, id, state);
        return (new HostGoogleAriView { Target = target, State = state }, null);
    }

    public async Task<bool> DeleteAsync(string hotelId)
    {
        var id = NormalizeHotelId(hotelId);
        var existing = await _store.GetAsync<HostGoogleAriTarget>(HostCollections.GoogleAri, id);
        if (existing is null)
            return false;
        await _store.DeleteAsync(HostCollections.GoogleAri, id);
        await _store.DeleteAsync(HostCollections.GoogleAriState, id);
        return true;
    }

    public async Task OnChannelPublishedAsync(string channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return;
        foreach (var target in await _store.ListAsync<HostGoogleAriTarget>(HostCollections.GoogleAri))
        {
            if (!target.Enabled)
                continue;
            if (!string.Equals(target.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            await PushAsync(target.HotelId, force: false);
        }
    }

    public async Task<(HostGoogleAriPushResult? Result, int Status, string? Error)> PushAsync(string hotelId, bool force)
    {
        var id = NormalizeHotelId(hotelId);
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

    public async Task<(string? Xml, string? Error)> LandingPagesAsync(string hotelId)
    {
        var view = await ReadAsync(hotelId);
        if (view is null)
            return (null, "google-target-missing");
        if (string.IsNullOrWhiteSpace(view.Target.LandingPageBaseUrl))
            return (null, "landing-page-required");
        var xml = HostGoogleAriXml.BuildLandingPages(view.Target);
        return HostGoogleAriXml.TryValidate(xml, out var error) ? (xml, null) : (null, error);
    }

    public async Task<(string? Xml, string? Error)> HotelListAsync(string hotelId)
    {
        var view = await ReadAsync(hotelId);
        if (view is null)
            return (null, "google-target-missing");
        if (string.IsNullOrWhiteSpace(view.Target.PropertyName))
            return (null, "property-name-required");
        var xml = HostGoogleAriXml.BuildHotelList(view.Target);
        return HostGoogleAriXml.TryValidate(xml, out var error) ? (xml, null) : (null, error);
    }

    public async Task<(HostGoogleAriPreview? Preview, string? Error)> PreviewAsync(string hotelId)
    {
        var id = NormalizeHotelId(hotelId);
        var built = await BuildMessagesAsync(id);
        if (built.Error is not null)
            return (null, built.Error);
        var (hotelList, hotelListError) = await HotelListAsync(id);
        if (hotelListError is not null)
            return (null, hotelListError);
        var (landingPages, landingError) = await LandingPagesAsync(id);
        if (landingError is not null)
            return (null, landingError);
        return (new HostGoogleAriPreview
        {
            HotelId = id,
            ChannelId = built.Target!.ChannelId,
            Hash = HostGoogleAriXml.PayloadHash(built.Messages!),
            HotelListXml = hotelList!,
            LandingPagesXml = landingPages!,
            Messages = built.Messages!.ToList()
        }, null);
    }

    private async Task<(HostGoogleAriPushResult? Result, int Status, string? Error)> PushCoreAsync(string hotelId, bool force)
    {
        var target = await _store.GetAsync<HostGoogleAriTarget>(HostCollections.GoogleAri, hotelId);
        if (target is null)
            return (null, 404, "google-target-missing");
        if (!target.Enabled && !force)
            return (null, 409, "google-disabled");

        var built = await BuildMessagesAsync(hotelId);
        if (built.Error is not null)
            return await FailAsync(target, built.Status, built.Error);

        var messages = built.Messages!;
        var hash = HostGoogleAriXml.PayloadHash(messages);
        var now = DateTimeOffset.UtcNow;
        var state = await _store.GetAsync<HostGoogleAriState>(HostCollections.GoogleAriState, hotelId)
            ?? new HostGoogleAriState { HotelId = hotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = now;
        state.LastPayloadHash = hash;
        state.ChannelId = target.ChannelId;

        if (!force && string.Equals(state.LastPushedHash, hash, StringComparison.OrdinalIgnoreCase))
        {
            await _store.SaveAsync(HostCollections.GoogleAriState, hotelId, state);
            return (new HostGoogleAriPushResult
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
            await _store.SaveAsync(HostCollections.GoogleAriState, hotelId, state);
            return (new HostGoogleAriPushResult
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
                return await FailAsync(target, 502, "google-unreachable:" + ex.Message, hash, messages.Count);
            }

            var body = await response.Content.ReadAsStringAsync();
            var (accepted, error) = HostGoogleAriXml.ReadResponse((int)response.StatusCode, body);
            if (!accepted)
                return await FailAsync(target, 502, error ?? "google-rejected", hash, messages.Count);
        }

        state.LastPushedHash = hash;
        state.LastSuccessUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = null;
        state.LastError = null;
        state.LastDryRun = false;
        await _store.SaveAsync(HostCollections.GoogleAriState, hotelId, state);
        return (new HostGoogleAriPushResult
        {
            HotelId = hotelId,
            ChannelId = target.ChannelId,
            Accepted = true,
            Hash = hash,
            Messages = messages.Count,
            State = state
        }, 200, null);
    }

    private async Task<(HostGoogleAriPushResult? Result, int Status, string? Error)> FailAsync(
        HostGoogleAriTarget target,
        int status,
        string error,
        string? hash = null,
        int messages = 0)
    {
        var state = await _store.GetAsync<HostGoogleAriState>(HostCollections.GoogleAriState, target.HotelId)
            ?? new HostGoogleAriState { HotelId = target.HotelId, ChannelId = target.ChannelId };
        state.LastAttemptUtc = DateTimeOffset.UtcNow;
        state.LastFailureUtc = state.LastAttemptUtc;
        state.LastError = error;
        if (!string.IsNullOrWhiteSpace(hash))
            state.LastPayloadHash = hash;
        await _store.SaveAsync(HostCollections.GoogleAriState, target.HotelId, state);
        return (new HostGoogleAriPushResult
        {
            HotelId = target.HotelId,
            ChannelId = target.ChannelId,
            Hash = hash,
            Error = error,
            Messages = messages,
            State = state
        }, status, error);
    }

    private async Task<(HostGoogleAriTarget? Target, IReadOnlyList<HostGoogleAriMessage>? Messages, int Status, string? Error)> BuildMessagesAsync(string hotelId)
    {
        var target = await _store.GetAsync<HostGoogleAriTarget>(HostCollections.GoogleAri, hotelId);
        if (target is null)
            return (null, null, 404, "google-target-missing");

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

        IReadOnlyList<HostGoogleAriMessage> messages;
        try
        {
            messages = HostGoogleAriXml.BuildAll(target, availability, rates, now);
        }
        catch (Exception ex)
        {
            return (target, null, 500, "xml-build-failed:" + ex.Message);
        }

        foreach (var message in messages)
        {
            if (!HostGoogleAriXml.TryValidate(message.Xml, out var invalid))
                return (target, null, 500, invalid ?? "xml-invalid");
        }

        return (target, messages, 200, null);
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

    public static string NormalizeHotelId(string? hotelId)
        => HostHotelId.Normalize(hotelId);
}
