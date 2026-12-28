using HotelDruid.Api.Models;
using HotelDruid.Channels;

namespace HotelDruid.Api.Services;

/// <summary>
/// Picks the cost profile that applies to a room on a stay date.
/// Room-group and dated profiles win over the hotel default.
/// </summary>
public static class TariffCostProfileLookup
{
    public static TariffCostProfileStorageModel? Select(
        List<(string Id, TariffCostProfileStorageModel Doc)> profiles,
        DateOnly day,
        string? roomId,
        List<(string Id, ChannelRoomType Doc)> roomTypes)
    {
        bool MatchesRoom(TariffCostProfileStorageModel p)
        {
            if (!string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase))
                return true;
            if (p.RoomIds is { Count: > 0 } && roomId is not null)
                return p.RoomIds.Contains(roomId, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(p.RoomGroupId) && roomId is not null)
            {
                var group = roomTypes.FirstOrDefault(g => string.Equals(g.Id, p.RoomGroupId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g.Doc.Id, p.RoomGroupId, StringComparison.OrdinalIgnoreCase));
                return group.Doc?.RoomIds.Contains(roomId, StringComparer.OrdinalIgnoreCase) == true;
            }
            return string.IsNullOrWhiteSpace(roomId);
        }

        bool MatchesPeriod(TariffCostProfileStorageModel p)
        {
            if (string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase) || p.PeriodStart is null || p.PeriodEnd is null)
                return string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase) || (p.PeriodStart is null && p.PeriodEnd is null);
            return day >= p.PeriodStart && day <= p.PeriodEnd;
        }

        var datedRoom = profiles.Select(p => p.Doc).Where(p => MatchesRoom(p) && MatchesPeriod(p) && p.PeriodStart is not null
            && string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)).ToList();
        if (datedRoom.Count > 0)
            return datedRoom[0];
        var datedHotel = profiles.Select(p => p.Doc).Where(p => MatchesPeriod(p) && p.PeriodStart is not null
            && !string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)).ToList();
        if (datedHotel.Count > 0)
            return datedHotel[0];
        var roomDefault = profiles.Select(p => p.Doc).FirstOrDefault(p => MatchesRoom(p)
            && string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)
            && (p.PeriodStart is null || string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase)));
        if (roomDefault is not null)
            return roomDefault;
        return profiles.Select(p => p.Doc).FirstOrDefault(p =>
            !string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase) || p.PeriodStart is null));
    }
}
