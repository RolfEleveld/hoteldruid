using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HotelDruid.Channels;

/// <summary>
/// Content hash of an availability or rate snapshot. ComputedAt is left out so
/// an unchanged snapshot keeps the same hash and does not rewrite cached state.
/// </summary>
public static class ChannelSnapshotHash
{
    public static string Availability(ChannelAvailabilitySnapshot snapshot)
    {
        var body = new
        {
            snapshot.ChannelId,
            snapshot.From,
            snapshot.To,
            snapshot.Sets
        };
        return Hash(body);
    }

    public static string Rates(string channelId, IReadOnlyList<ChannelOffer> offers, IReadOnlyList<ChannelRoomRatePlans> ratePlans)
        => Rates(channelId, offers, ratePlans, "EUR", true, [], []);

    public static string Rates(
        string channelId,
        IReadOnlyList<ChannelOffer> offers,
        IReadOnlyList<ChannelRoomRatePlans> ratePlans,
        string? currency,
        bool needsApproval,
        IReadOnlyList<ChannelRoomType>? roomTypes,
        IReadOnlyList<ChannelOfferRate>? offerRates)
        => Hash(new
        {
            channelId,
            offers,
            ratePlans,
            currency = string.IsNullOrWhiteSpace(currency) ? "EUR" : currency.Trim(),
            needsApproval,
            roomTypes = roomTypes ?? [],
            offerRates = offerRates ?? []
        });

    public static int ClampHorizon(int days)
    {
        if (days <= 0)
            return ChannelLimits.AvailabilityHorizonDays;
        if (days > ChannelLimits.MaxAvailabilityHorizonDays)
            return ChannelLimits.MaxAvailabilityHorizonDays;
        return days;
    }

    private static string Hash(object body)
    {
        var json = JsonSerializer.Serialize(body, ChannelHostJson.Options);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
