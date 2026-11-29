namespace HotelDruid.Shared;

/// <summary>
/// The address a printed code uses to open a stay.
/// A desk on this machine uses the installed app name. A desk on a public address uses that address.
/// </summary>
public static class DeskLink
{
    public static string Booking(string? origin, string bookingId)
    {
        var path = "bookings?selectedId=" + Uri.EscapeDataString(bookingId ?? "");
        if (string.IsNullOrWhiteSpace(origin) || IsLocal(origin))
            return "web+hoteldruid://" + path;
        return origin.TrimEnd('/') + "/" + path;
    }

    public static string? Origin(string? scheme, string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return null;

        var name = host.Trim();
        if (IsLocalHost(HostName(name)))
            return null;

        var safeScheme = string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase) ? "http" : "https";
        return safeScheme + "://" + name;
    }

    private static bool IsLocal(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
            return true;
        return IsLocalHost(uri.Host);
    }

    private static string HostName(string host)
    {
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            return end > 1 ? host[1..end] : host;
        }

        var colon = host.LastIndexOf(':');
        return colon > 0 ? host[..colon] : host;
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || host.Equals("::1", StringComparison.OrdinalIgnoreCase);
}
