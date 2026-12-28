namespace HotelDruid.Api.Services;

/// <summary>
/// Request correlation for logs and SIEM events. Incoming reverse-proxy or
/// client headers win; otherwise the ASP.NET trace identifier is used.
/// </summary>
public static class RequestCorrelation
{
    public const string HeaderName = "X-Correlation-ID";
    public const string RequestIdHeaderName = "X-Request-ID";
    public const string ItemKey = "CorrelationId";
    public const string ScopeKey = "CorrelationId";

    public static string Resolve(HttpContext context)
    {
        if (TryHeader(context, HeaderName, out var correlation))
            return correlation;
        if (TryHeader(context, RequestIdHeaderName, out var requestId))
            return requestId;
        return string.IsNullOrWhiteSpace(context.TraceIdentifier)
            ? Guid.NewGuid().ToString("N")
            : context.TraceIdentifier;
    }

    public static string? Current(IHttpContextAccessor? accessor)
    {
        var context = accessor?.HttpContext;
        if (context is null)
            return null;

        if (context.Items.TryGetValue(ItemKey, out var value) && value is string text && !string.IsNullOrWhiteSpace(text))
            return text;

        return string.IsNullOrWhiteSpace(context.TraceIdentifier) ? null : context.TraceIdentifier;
    }

    private static bool TryHeader(HttpContext context, string name, out string value)
    {
        value = "";
        if (!context.Request.Headers.TryGetValue(name, out var header))
            return false;

        var text = header.ToString().Trim();
        if (string.IsNullOrWhiteSpace(text))
            return false;

        value = text;
        return true;
    }
}
