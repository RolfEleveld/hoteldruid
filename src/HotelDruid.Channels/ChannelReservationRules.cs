namespace HotelDruid.Channels;

/// <summary>
/// Room assignment for an incoming channel reservation.
/// A conflict leaves the stay on the waiting list without holding a room.
/// </summary>
public static class ChannelReservationRules
{
    public static bool TryStay(string? arrival, string? departure, out DateOnly start, out DateOnly end, out string? error)
    {
        start = default;
        end = default;
        error = null;
        if (string.IsNullOrWhiteSpace(arrival) || string.IsNullOrWhiteSpace(departure))
        {
            error = "dates-required";
            return false;
        }

        if (!DateOnly.TryParse(arrival.Trim(), out start) || !DateOnly.TryParse(departure.Trim(), out end))
        {
            error = "dates-invalid";
            return false;
        }

        if (end <= start)
        {
            error = "dates-invalid";
            return false;
        }

        return true;
    }

    public static string NormalizeKind(string? kind)
    {
        var value = (kind ?? "").Trim().ToLowerInvariant();
        return value == ChannelLimits.KindBooking ? ChannelLimits.KindBooking : ChannelLimits.KindReservation;
    }

    public static string NormalizeEvent(string? eventName)
    {
        var value = (eventName ?? "").Trim().ToLowerInvariant();
        if (value is ChannelLimits.EventCancelled or "cancel")
            return ChannelLimits.EventCancelled;
        if (value is ChannelLimits.EventModified or "modify")
            return ChannelLimits.EventModified;
        return ChannelLimits.EventNew;
    }

    public static bool IsChangeEvent(string? eventName)
    {
        var value = NormalizeEvent(eventName);
        return value is ChannelLimits.EventModified or ChannelLimits.EventCancelled;
    }

    public static string GroupKey(string? bookingReference, string? firstRoomReference)
    {
        if (!string.IsNullOrWhiteSpace(bookingReference))
            return bookingReference.Trim();
        return string.IsNullOrWhiteSpace(firstRoomReference) ? "" : firstRoomReference.Trim();
    }

    public static bool InstantConfirm(string kind, bool needsApproval)
        => !needsApproval && string.Equals(kind, ChannelLimits.KindBooking, StringComparison.OrdinalIgnoreCase);

    public static bool StayFree(
        string roomId,
        IReadOnlyDictionary<string, ChannelRoomInfo> rooms,
        IReadOnlyList<ChannelStayInfo> stays,
        DateOnly arrival,
        DateOnly departure)
    {
        if (!rooms.TryGetValue(roomId, out var room) || !ChannelAvailability.RoomSellable(room))
            return false;

        foreach (var night in ChannelAvailability.Nights(arrival, departure))
        {
            var taken = stays.Any(stay =>
                string.Equals(stay.RoomId, roomId, StringComparison.OrdinalIgnoreCase)
                && ChannelAvailability.OccupiesNight(stay, night));
            if (taken)
                return false;
        }

        return true;
    }

    public static int OccupiedOnBusiestNight(
        IReadOnlyList<string> roomIds,
        IReadOnlyList<ChannelStayInfo> stays,
        DateOnly arrival,
        DateOnly departure)
    {
        var busiest = 0;
        foreach (var night in ChannelAvailability.Nights(arrival, departure))
        {
            var occupied = roomIds.Count(roomId => stays.Any(stay =>
                string.Equals(stay.RoomId, roomId, StringComparison.OrdinalIgnoreCase)
                && ChannelAvailability.OccupiesNight(stay, night)));
            if (occupied > busiest)
                busiest = occupied;
        }

        return busiest;
    }

    public static string? PickRoom(
        IReadOnlyList<string> roomIds,
        IReadOnlyDictionary<string, ChannelRoomInfo> rooms,
        IReadOnlyList<ChannelStayInfo> stays,
        DateOnly arrival,
        DateOnly departure,
        string? requestedRoomId)
    {
        if (!string.IsNullOrWhiteSpace(requestedRoomId))
        {
            var requested = requestedRoomId.Trim();
            if (!roomIds.Contains(requested, StringComparer.OrdinalIgnoreCase))
                return null;
            return StayFree(requested, rooms, stays, arrival, departure) ? requested : null;
        }

        foreach (var roomId in roomIds
            .Where(id => rooms.ContainsKey(id))
            .OrderBy(id => rooms[id].Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(id => id, StringComparer.OrdinalIgnoreCase))
        {
            if (StayFree(roomId, rooms, stays, arrival, departure))
                return roomId;
        }

        return null;
    }
}
