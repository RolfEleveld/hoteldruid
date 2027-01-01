namespace HotelDruid.Shared;

/// <summary>
/// Which role may open a desk page and the API folder behind it.
/// A person with several roles keeps every matching folder.
/// The administrator role keeps the whole hotel. No other role gains it by calling an API.
/// </summary>
public static class DeskAccess
{
    public const string Administrator = "administrator";
    public const string Clerk = "clerk";
    public const string RoomService = "room-service";
    public const string Reports = "reports";
    public const string Messages = "messages";

    public static bool IsOpen(string? path)
    {
        var value = Normalize(path);
        return value == "/health"
            || value.StartsWith("/health/", StringComparison.Ordinal)
            || value == "/api/status"
            || value == "/api/system/identity-front"
            || value == "/api/system/activate"
            || value == "/api/system/update/trigger"
            || IsLinkChannel(value);
    }

    /// <summary>
    /// The publisher's channel. Callers send the shared secret, not a desk login.
    /// A subscriber is not reachable, so these are the only routes it calls.
    /// </summary>
    public static bool IsLinkChannel(string? path)
    {
        var value = Normalize(path);
        return value is "/api/link/push" or "/api/link/feed" or "/api/link/heartbeat" or "/api/link/log"
            or "/api/link/snapshot" or "/api/link/keep"
            || value.StartsWith("/api/link/query/", StringComparison.Ordinal);
    }

    public static bool IsGuarded(string? path)
    {
        var value = Normalize(path);
        return value.StartsWith("/api/", StringComparison.Ordinal)
            || value == "/mcp"
            || value.StartsWith("/mcp/", StringComparison.Ordinal);
    }

    public static bool IsSelf(string? path)
        => Normalize(path) == "/api/me";

    public static bool Allows(string? path, string? method, IEnumerable<string>? roles)
        => DeskRoleMaskExtensions.ToMask(roles).Allows(RequiredMask(path, method));

    public static DeskRoleMask RequiredMask(string? path, string? method)
    {
        var value = Normalize(path);
        var read = IsRead(method);

        if (IsSelf(value) || value.StartsWith("/api/pat", StringComparison.OrdinalIgnoreCase))
            return DeskRoleMask.AnySignedIn;

        if (IsUnder(value, "/api/channels"))
            return DeskRoleMask.Administrator;

        if (value == "/mcp" || value.StartsWith("/mcp/", StringComparison.Ordinal))
            return DeskRoleMask.Clerk | DeskRoleMask.RoomService;

        if (IsUnder(value, "/api/rooms") && value.EndsWith("/condition", StringComparison.OrdinalIgnoreCase)
            && string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase))
            return DeskRoleMask.Clerk | DeskRoleMask.RoomService;

        if (IsUnder(value, "/api/rooms"))
        {
            if (read)
                return DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.CalendarDisplay;
            return DeskRoleMask.Clerk;
        }

        if (IsUnder(value, "/api/calendar"))
        {
            if (value.StartsWith("/api/calendar/export", StringComparison.OrdinalIgnoreCase))
                return DeskRoleMask.Clerk | DeskRoleMask.RoomService;
            return DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.CalendarDisplay;
        }

        if (IsUnder(value, "/api/bookings")
            || IsUnder(value, "/api/booking-guests")
            || IsUnder(value, "/api/cancelled-bookings")
            || IsUnder(value, "/api/stay-groups")
            || IsUnder(value, "/api/guest-files"))
        {
            if (read)
                return DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.CalendarDisplay;
            return DeskRoleMask.Clerk;
        }

        if (IsUnder(value, "/api/inventory"))
            return DeskRoleMask.RoomService;

        if (IsUnder(value, "/api/ledger/lines") || IsUnder(value, "/api/money-history") || IsUnder(value, "/api/ledger"))
        {
            if (IsUnder(value, "/api/money-history") && !read)
                return DeskRoleMask.Clerk;
            if (read)
                return DeskRoleMask.Clerk | DeskRoleMask.Reports;
            return DeskRoleMask.Clerk;
        }

        if (IsUnder(value, "/api/dispatch"))
        {
            if (read)
                return DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.Reports | DeskRoleMask.Messages;
            return DeskRoleMask.Clerk | DeskRoleMask.Messages;
        }

        if (IsUnder(value, "/api/system/ask/query")
            || (value == "/api/system/ask" && read))
            return DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.Reports;

        if (IsUnder(value, "/api/reports"))
            return DeskRoleMask.Clerk | DeskRoleMask.Reports;

        if (IsUnder(value, "/api/clients") || IsUnder(value, "/api/bookers")
            || IsUnder(value, "/api/tariffs") || IsUnder(value, "/api/tariff-assignments")
            || IsUnder(value, "/api/tariff-seasons") || IsUnder(value, "/api/extra-costs")
            || IsUnder(value, "/api/assignment-rules") || IsUnder(value, "/api/booking-costs")
            || IsUnder(value, "/api/cash-registers") || IsUnder(value, "/api/expenses")
            || IsUnder(value, "/api/pos-sales") || IsUnder(value, "/api/documents")
            || IsUnder(value, "/api/contract-templates") || IsUnder(value, "/api/periods")
            || IsUnder(value, "/api/night-audits"))
            return DeskRoleMask.Clerk;

        if (IsUnder(value, "/api/messages"))
            return DeskRoleMask.Clerk;

        if (value == "/api/compliance/active-fields" && read)
            return DeskRoleMask.Clerk;

        if (IsUnder(value, "/api/billing") || IsUnder(value, "/api/privacy") || IsUnder(value, "/api/maintenance") || IsUnder(value, "/api/events") || IsUnder(value, "/api/compliance"))
            return DeskRoleMask.Administrator;

        if (IsUnder(value, "/api/access") || value == "/api/role-confirmations")
            return DeskRoleMask.Administrator;

        return DeskRoleMask.Administrator;
    }

    public static string RequiredLabel(string? path, string? method)
    {
        var mask = RequiredMask(path, method);
        if ((mask & DeskRoleMask.AnySignedIn) != 0)
            return "signed-in";
        var names = mask.Names();
        return names.Count == 0 ? Administrator : string.Join(",", names);
    }

    public static bool AllowsPage(string? path, IEnumerable<string>? roles)
    {
        if (Has(roles, Administrator))
            return true;

        var value = Normalize(path);
        if (value == "/")
            return Has(roles, Clerk) || Has(roles, RoomService);

        if (value == "/profile" || value == "/protocol")
            return Has(roles, Clerk) || Has(roles, RoomService) || Has(roles, Reports);

        if (value == "/access")
            return Has(roles, Administrator);

        var api = "/api/" + FolderForPage(value);
        return Allows(api, "GET", roles);
    }

    private static string FolderForPage(string path)
    {
        var slash = path.IndexOf('/', 1);
        var segment = slash < 0 ? path[1..] : path[1..slash];
        return segment switch
        {
            "calendar" => "rooms",
            "arrival" or "received" or "cancelled-bookings" or "booking-guests" or "booking-finance" => "bookings",
            "point-of-sale" => "pos-sales",
            "money-history" => "ledger/lines",
            "performance" => "reports",
            "night-audit" => "night-audits",
            "debtors" => "billing/debtors",
            "dunning" => "billing/dunning",
            _ => segment
        };
    }

    private static bool IsUnder(string path, string prefix)
        => path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsRead(string? method)
        => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);

    private static bool Has(IEnumerable<string>? roles, string role)
    {
        if (roles is null)
            return false;
        foreach (var value in roles)
        {
            if (string.Equals(value, role, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";
        var value = path.Trim();
        var query = value.IndexOfAny(['?', '#']);
        if (query >= 0)
            value = value[..query];
        if (value.Length > 1)
            value = value.TrimEnd('/');
        if (!value.StartsWith('/'))
            value = "/" + value;
        return value;
    }
}
