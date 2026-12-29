namespace HotelDruid.Client.Services;

/// <summary>
/// When no sign-in supplies a name, the desk asks for one on Profile
/// and keeps every other desk page closed until that name is saved.
/// </summary>
public static class DeskNameGate
{
    public static bool NeedsName(bool fromIdentity, string? name)
        => !fromIdentity && string.IsNullOrWhiteSpace(name);

    public static bool IsExempt(string? path)
    {
        var normalized = Normalize(path);
        return normalized.Equals("/profile", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("/not-found", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/authentication", StringComparison.OrdinalIgnoreCase);
    }

    public static string LocalReturnUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "/";

        var value = raw.Trim();
        if (value.StartsWith("//", StringComparison.Ordinal)
            || value.Contains('\\', StringComparison.Ordinal)
            || value.Contains("://", StringComparison.Ordinal)
            || value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('\r', StringComparison.Ordinal))
        {
            return "/";
        }

        if (!value.StartsWith('/'))
            value = "/" + value;

        if (value.StartsWith("//", StringComparison.Ordinal))
            return "/";

        var path = value.Split('?', '#')[0];
        if (IsExempt(path) && path.Equals("/profile", StringComparison.OrdinalIgnoreCase))
            return "/";

        return value;
    }

    public static string ProfileHref(string? currentRelative)
    {
        var target = LocalReturnUrl(string.IsNullOrWhiteSpace(currentRelative) ? "/" : "/" + currentRelative.TrimStart('/'));
        if (target == "/")
            return "/profile";
        return "/profile?returnUrl=" + Uri.EscapeDataString(target);
    }

    private static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";
        var value = path.Trim();
        var cut = value.IndexOfAny(['?', '#']);
        if (cut >= 0)
            value = value[..cut];
        if (!value.StartsWith('/'))
            value = "/" + value;
        return value.Length > 1 ? value.TrimEnd('/') : value;
    }
}
