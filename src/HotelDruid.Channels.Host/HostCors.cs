namespace HotelDruid.Channels.Host;

public static class HostCors
{
    public static IReadOnlyList<string> Origins(HostOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AllowedWidgetOrigins))
            return [];
        return options.AllowedWidgetOrigins
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsAllowed(HostOptions options, string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
            return false;
        return Origins(options).Contains(origin.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public static void Apply(HttpContext context, HostOptions options)
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (!IsAllowed(options, origin))
            return;

        context.Response.Headers["Access-Control-Allow-Origin"] = origin;
        context.Response.Headers["Vary"] = "Origin";
        context.Response.Headers["Access-Control-Allow-Methods"] = "GET,POST,OPTIONS";
        context.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type, Accept";
        context.Response.Headers["Access-Control-Max-Age"] = "600";
    }
}
