namespace HotelDruid.Channels;

/// <summary>
/// Availability for a channel set is derived from hotel rooms and stays.
/// A night is free when the room is not held and is not blocked or in maintenance.
/// Departure morning is free. OTAs publish Daily offers only.
/// </summary>
public static class ChannelAvailability
{
    public static bool RoomSellable(ChannelRoomInfo room)
    {
        var condition = (room.Condition ?? "").Trim();
        return !condition.Equals("blocked", StringComparison.OrdinalIgnoreCase)
            && !condition.Equals("maintenance", StringComparison.OrdinalIgnoreCase);
    }

    public static bool OccupiesNight(ChannelStayInfo stay, DateOnly night)
        => stay.Arrival <= night && night < stay.Departure;

    public static int FreeRooms(
        IReadOnlyList<string> roomIds,
        IReadOnlyDictionary<string, ChannelRoomInfo> rooms,
        IReadOnlyList<ChannelStayInfo> stays,
        DateOnly night)
    {
        var free = 0;
        foreach (var roomId in roomIds)
        {
            if (!rooms.TryGetValue(roomId, out var room) || !RoomSellable(room))
                continue;
            var taken = stays.Any(stay =>
                string.Equals(stay.RoomId, roomId, StringComparison.OrdinalIgnoreCase)
                && OccupiesNight(stay, night));
            if (!taken)
                free++;
        }

        return free;
    }

    public static int Published(int freeRooms, bool closed, int? allotment)
    {
        if (closed || freeRooms <= 0)
            return 0;
        if (allotment is > 0)
            return Math.Min(freeRooms, allotment.Value);
        return freeRooms;
    }

    public static bool TryRange(string? from, string? to, out DateOnly start, out DateOnly end, out string? error)
    {
        start = default;
        end = default;
        error = null;
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
        {
            error = "dates-required";
            return false;
        }

        if (!DateOnly.TryParse(from.Trim(), out start) || !DateOnly.TryParse(to.Trim(), out end))
        {
            error = "dates-invalid";
            return false;
        }

        if (end <= start)
        {
            error = "dates-invalid";
            return false;
        }

        if (end.DayNumber - start.DayNumber > ChannelLimits.MaxAvailabilityNights)
        {
            error = "dates-too-long";
            return false;
        }

        return true;
    }

    public static IEnumerable<DateOnly> Nights(DateOnly from, DateOnly to)
    {
        for (var night = from; night < to; night = night.AddDays(1))
            yield return night;
    }
}
