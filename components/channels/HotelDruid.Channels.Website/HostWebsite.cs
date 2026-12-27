using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Hotel website sales channel. Quotes come from the cached website snapshot.
/// The hotel still enables which Daily offers that channel set sells.
/// </summary>
public sealed class HostWebsite
{
    private readonly HostFileStore _store;
    private readonly HostOptions _options;

    public HostWebsite(HostFileStore store, HostOptions options)
    {
        _store = store;
        _options = options;
    }

    public async Task<HostWebsiteView?> ReadAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var target = await _store.GetAsync<HostWebsiteTarget>(HostCollections.Website, id);
        if (target is null)
            return null;
        var state = await _store.GetAsync<HostWebsiteState>(HostCollections.WebsiteState, id)
            ?? new HostWebsiteState { HotelId = id, ChannelId = target.ChannelId };
        return new HostWebsiteView { Target = target, State = state };
    }

    public async Task<(HostWebsiteView? View, string? Error)> SaveAsync(string hotelId, HostWebsiteTarget incoming)
    {
        var id = HostHotelId.Normalize(hotelId);
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");
        if (incoming.Enabled && !_options.SecurePath)
            return (null, "secure-path-required");

        var target = new HostWebsiteTarget
        {
            HotelId = id,
            ChannelId = incoming.ChannelId.Trim(),
            LandingPageBaseUrl = (incoming.LandingPageBaseUrl ?? "").Trim(),
            EnabledOfferIds = CopyIds(incoming.EnabledOfferIds),
            EnabledTariffIds = CopyIds(incoming.EnabledTariffIds),
            Enabled = incoming.Enabled
        };
        await _store.SaveAsync(HostCollections.Website, id, target);
        var state = await _store.GetAsync<HostWebsiteState>(HostCollections.WebsiteState, id)
            ?? new HostWebsiteState { HotelId = id, ChannelId = target.ChannelId };
        state.ChannelId = target.ChannelId;
        await _store.SaveAsync(HostCollections.WebsiteState, id, state);
        return (new HostWebsiteView { Target = target, State = state }, null);
    }

    public async Task<bool> DeleteAsync(string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var existing = await _store.GetAsync<HostWebsiteTarget>(HostCollections.Website, id);
        if (existing is null)
            return false;
        await _store.DeleteAsync(HostCollections.Website, id);
        await _store.DeleteAsync(HostCollections.WebsiteState, id);
        return true;
    }

    public async Task<(HostQuoteResult? Result, string? Error)> FilterQuoteAsync(
        HostTokenRecord token,
        HostQuoteResult quote)
    {
        var hotelId = string.IsNullOrWhiteSpace(token.HotelId) ? "hotel" : token.HotelId;
        var view = await ReadAsync(hotelId);
        if (view is null)
            return (quote, null);
        if (!string.Equals(view.Target.ChannelId, token.ChannelId, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(token.ChannelId, ChannelLimits.WebsiteChannelId, StringComparison.OrdinalIgnoreCase))
            return (quote, null);
        if (!view.Target.Enabled)
            return (null, "website-disabled");

        if (view.Target.EnabledOfferIds.Count > 0)
        {
            quote.Quotes = quote.Quotes
                .Where(row => view.Target.EnabledOfferIds.Contains(row.OfferId, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        if (view.Target.EnabledTariffIds.Count > 0)
        {
            quote.Quotes = quote.Quotes
                .Where(row => view.Target.EnabledTariffIds.Contains(row.TariffId, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        var state = view.State;
        state.LastQuoteUtc = DateTimeOffset.UtcNow;
        state.LastError = null;
        await _store.SaveAsync(HostCollections.WebsiteState, HostHotelId.Normalize(hotelId), state);
        return (quote, null);
    }

    private static List<string> CopyIds(List<string>? source)
        => (source ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
