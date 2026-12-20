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

    private static readonly string[] ClerkOnly = [Clerk];
    private static readonly string[] ClerkAndReports = [Clerk, Reports];
    private static readonly string[] ClerkAndHouse = [Clerk, RoomService];
    private static readonly string[] HouseOnly = [RoomService];
    private static readonly string[] ClerkAndMessages = [Clerk, Messages];
    private static readonly string[] DeskPeople = [Clerk, RoomService];

    private static readonly (string Prefix, string[] Roles)[] Folders =
    [
        ("/api/ledger/lines", ClerkAndReports),
        ("/api/rooms", ClerkAndHouse),
        ("/api/calendar", ClerkAndHouse),
        ("/api/bookings", ClerkAndHouse),
        ("/api/booking-guests", ClerkAndHouse),
        ("/api/cancelled-bookings", ClerkAndHouse),
        ("/api/stay-groups", ClerkAndHouse),
        ("/api/guest-files", ClerkAndHouse),
        ("/api/inventory", HouseOnly),
        ("/api/clients", ClerkOnly),
        ("/api/bookers", ClerkOnly),
        ("/api/tariffs", ClerkOnly),
        ("/api/tariff-assignments", ClerkOnly),
        ("/api/tariff-seasons", ClerkOnly),
        ("/api/extra-costs", ClerkOnly),
        ("/api/assignment-rules", ClerkOnly),
        ("/api/booking-costs", ClerkOnly),
        ("/api/cash-registers", ClerkOnly),
        ("/api/expenses", ClerkOnly),
        ("/api/pos-sales", ClerkOnly),
        ("/api/ledger", ClerkOnly),
        ("/api/reports", ClerkAndReports),
        ("/api/documents", ClerkOnly),
        ("/api/messages", ClerkAndMessages),
    ];

    public static bool IsOpen(string? path)
    {
        var value = Normalize(path);
        return value == "/health"
            || value.StartsWith("/health/", StringComparison.Ordinal)
            || value == "/api/status"
            || value == "/api/system/identity-front"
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

    public static bool Allows(string? path, string? method, IEnumerable<string>? roles)
    {
        if (Has(roles, Administrator))
            return true;

        var value = Normalize(path);
        if (value == "/mcp" || value.StartsWith("/mcp/", StringComparison.Ordinal))
            return Has(roles, Clerk) || Has(roles, RoomService);

        if (IsUnder(value, "/api/ledger/lines") || IsUnder(value, "/api/money-history"))
        {
            if (IsRead(method))
                return Has(roles, Clerk) || Has(roles, Reports);
            return Has(roles, Clerk);
        }

        if (IsUnder(value, "/api/dispatch"))
        {
            if (IsRead(method))
                return Has(roles, Clerk) || Has(roles, RoomService) || Has(roles, Reports) || Has(roles, Messages);
            return Has(roles, Clerk) || Has(roles, Messages);
        }

        if (IsUnder(value, "/api/system/ask/query")
            || (value == "/api/system/ask" && IsRead(method)))
            return Has(roles, Clerk) || Has(roles, RoomService) || Has(roles, Reports);

        foreach (var folder in Folders)
        {
            if (!Matches(value, folder.Prefix))
                continue;
            return folder.Roles.Any(role => Has(roles, role));
        }

        return false;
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

        var api = "/api/" + FolderForPage(value);
        if (api == "/api/ledger/lines")
            return Allows(api, "GET", roles);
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
            _ => segment
        };
    }

    private static bool IsUnder(string path, string prefix)
        => path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

    private static bool Matches(string path, string prefix) => IsUnder(path, prefix);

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

    private static string Normalize(string? path)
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
