namespace HotelDruid.Channels.Host;

public static class HostHotelId
{
    public static string Normalize(string? hotelId)
    {
        var id = string.IsNullOrWhiteSpace(hotelId) ? "hotel" : hotelId.Trim();
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..", StringComparison.Ordinal))
            return "hotel";
        return id;
    }
}
