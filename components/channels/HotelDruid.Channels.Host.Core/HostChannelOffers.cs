using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Hotel configuration decides which Daily offers a channel sells. A channel
/// set names those offers. A connector rate-plan map, when it has rows, keeps
/// only the mapped offers. Disabled offers and room types stay unpublished.
/// </summary>
public static class HostChannelOffers
{
    public static HashSet<string> SoldOfferIds(HostCachedAvailability? availability)
    {
        var sold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (availability?.Snapshot.Sets is null)
            return sold;
        foreach (var set in availability.Snapshot.Sets)
        {
            if (set.Closed)
                continue;
            foreach (var offer in set.Offers)
            {
                if (!string.IsNullOrWhiteSpace(offer.OfferId))
                    sold.Add(offer.OfferId);
            }
        }
        return sold;
    }

    public static bool AllowsOffer(
        string? offerId,
        HostCachedRates rates,
        HostCachedAvailability? availability,
        IReadOnlyDictionary<string, string>? ratePlanMap)
    {
        if (string.IsNullOrWhiteSpace(offerId))
            return false;
        if (availability is not null && !SoldOfferIds(availability).Contains(offerId))
            return false;
        if (rates.Offers.Count > 0)
        {
            var offer = rates.Offers.FirstOrDefault(row =>
                string.Equals(row.Id, offerId, StringComparison.OrdinalIgnoreCase));
            if (offer is null || !offer.Enabled)
                return false;
        }

        if (ratePlanMap is { Count: > 0 } && !ratePlanMap.ContainsKey(offerId))
            return false;
        return true;
    }

    public static bool AllowsRoomType(string? roomTypeId, HostCachedRates rates)
    {
        if (string.IsNullOrWhiteSpace(roomTypeId) || rates.RoomTypes.Count == 0)
            return true;
        var room = rates.RoomTypes.FirstOrDefault(row =>
            string.Equals(row.Id, roomTypeId, StringComparison.OrdinalIgnoreCase));
        return room is null || room.Enabled;
    }

    public static string Map(IReadOnlyDictionary<string, string>? map, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || map is null)
            return id;
        return map.TryGetValue(id, out var mapped) && !string.IsNullOrWhiteSpace(mapped) ? mapped.Trim() : id;
    }

    public static Dictionary<string, string> CopyMap(Dictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is null)
            return copy;
        foreach (var pair in source)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                continue;
            copy[pair.Key.Trim()] = pair.Value.Trim();
        }
        return copy;
    }
}
