namespace HotelDruid.Client.Services;

public static class DeskProtocol
{
    public const string Scheme = "web+hoteldruid";

    public static string? Route(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var value = raw.Trim();
        var prefix = Scheme + ":";
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var rest = value[prefix.Length..].TrimStart('/');
        if (rest.Length == 0)
            return "/";

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(rest);
        }
        catch (UriFormatException)
        {
            return null;
        }

        if (decoded.Contains('\\') || decoded.Contains(':') || decoded.Contains('@') || decoded.Contains('#') || decoded.Contains(' '))
            return null;

        var queryAt = decoded.IndexOf('?');
        var path = queryAt < 0 ? decoded : decoded[..queryAt];
        var query = queryAt < 0 ? "" : decoded[queryAt..];
        if (path.Contains("//") || path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(part => part is "." or ".."))
            return null;

        return "/" + path.TrimStart('/') + query;
    }

    public static string? RouteFromPage(string pageUri)
    {
        if (!Uri.TryCreate(pageUri, UriKind.Absolute, out var uri))
            return null;

        var query = uri.Query.StartsWith('?') ? uri.Query[1..] : uri.Query;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Decode(eq < 0 ? pair : pair[..eq]);
            if (!string.Equals(key, "url", StringComparison.OrdinalIgnoreCase))
                continue;

            return Route(Decode(eq < 0 ? "" : pair[(eq + 1)..]));
        }

        return null;
    }

    private static string Decode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return "";
        }
    }
}
