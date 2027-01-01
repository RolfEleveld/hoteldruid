using HotelDruid.Shared;

namespace HotelDruid.Pat;

public sealed record PatArea(string Id, string ReadScope, string WriteScope);

/// <summary>
/// Scopes per API area, each read or read-write. A token never grants more than its user.
/// </summary>
public static class PatScopes
{
    public static readonly PatArea[] Areas =
    [
        Area("rooms"),
        Area("calendar"),
        Area("bookings"),
        Area("clients"),
        Area("tariffs"),
        Area("cash"),
        Area("ledger"),
        Area("reports"),
        Area("documents"),
        Area("messages"),
        Area("dispatch"),
        Area("inventory"),
        Area("night-audit"),
        Area("ask"),
        Area("mcp"),
        Area("access"),
        Area("system"),
        Area("channels"),
        Area("events"),
        Area("compliance")
    ];

    public static string Read(string area) => area + ":read";
    public static string Write(string area) => area + ":write";

    public static IReadOnlyList<string> All { get; } =
        Areas.SelectMany(area => new[] { area.ReadScope, area.WriteScope }).ToArray();

    public static bool IsKnown(string? scope)
        => !string.IsNullOrWhiteSpace(scope)
           && All.Contains(scope.Trim(), StringComparer.OrdinalIgnoreCase);

    public static string Normalize(string scope) => scope.Trim().ToLowerInvariant();

    public static List<string> NormalizeAll(IEnumerable<string>? scopes)
    {
        var next = new List<string>();
        if (scopes is null)
            return next;
        foreach (var scope in scopes)
        {
            if (!IsKnown(scope))
                continue;
            var name = Normalize(scope);
            if (!next.Contains(name, StringComparer.Ordinal))
                next.Add(name);
        }
        return next;
    }

    public static IReadOnlyList<string> AllowedFor(IEnumerable<string>? roles)
    {
        var mask = DeskRoleMaskExtensions.ToMask(roles);
        var allowed = new List<string>();
        foreach (var area in Areas)
        {
            if (CanRead(mask, area.Id))
                allowed.Add(area.ReadScope);
            if (CanWrite(mask, area.Id))
                allowed.Add(area.WriteScope);
        }
        return allowed;
    }

    public static bool Fits(IEnumerable<string>? scopes, IEnumerable<string>? roles)
    {
        var allowed = AllowedFor(roles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in NormalizeAll(scopes))
        {
            if (!allowed.Contains(scope))
                return false;
        }
        return true;
    }

    public static string AreaOf(string? path)
    {
        var value = DeskAccess.Normalize(path);
        if (value == "/mcp" || value.StartsWith("/mcp/", StringComparison.Ordinal))
            return "mcp";
        if (IsUnder(value, "/api/rooms") || IsUnder(value, "/api/calendar"))
            return value.StartsWith("/api/calendar", StringComparison.OrdinalIgnoreCase) ? "calendar" : "rooms";
        if (IsUnder(value, "/api/bookings")
            || IsUnder(value, "/api/booking-guests")
            || IsUnder(value, "/api/cancelled-bookings")
            || IsUnder(value, "/api/stay-groups")
            || IsUnder(value, "/api/guest-files")
            || IsUnder(value, "/api/booking-costs"))
            return "bookings";
        if (IsUnder(value, "/api/clients") || IsUnder(value, "/api/bookers"))
            return "clients";
        if (IsUnder(value, "/api/tariffs") || IsUnder(value, "/api/tariff-assignments")
            || IsUnder(value, "/api/tariff-seasons") || IsUnder(value, "/api/extra-costs")
            || IsUnder(value, "/api/assignment-rules") || IsUnder(value, "/api/periods"))
            return "tariffs";
        if (IsUnder(value, "/api/cash-registers") || IsUnder(value, "/api/expenses")
            || IsUnder(value, "/api/pos-sales") || IsUnder(value, "/api/money-history"))
            return "cash";
        if (IsUnder(value, "/api/ledger"))
            return "ledger";
        if (IsUnder(value, "/api/reports"))
            return "reports";
        if (IsUnder(value, "/api/documents") || IsUnder(value, "/api/contract-templates"))
            return "documents";
        if (IsUnder(value, "/api/messages"))
            return "messages";
        if (IsUnder(value, "/api/dispatch"))
            return "dispatch";
        if (IsUnder(value, "/api/inventory"))
            return "inventory";
        if (IsUnder(value, "/api/night-audits"))
            return "night-audit";
        if (IsUnder(value, "/api/system/ask"))
            return "ask";
        if (IsUnder(value, "/api/access") || value == "/api/role-confirmations")
            return "access";
        if (IsUnder(value, "/api/channels"))
            return "channels";
        if (IsUnder(value, "/api/events"))
            return "events";
        if (value == "/api/compliance/active-fields")
            return "clients";
        if (IsUnder(value, "/api/compliance"))
            return "compliance";
        if (value == "/api/me" || IsUnder(value, "/api/pat"))
            return "self";
        return "system";
    }

    public static bool AllowsRequest(IEnumerable<string>? scopes, string? path, string? method)
    {
        var area = AreaOf(path);
        if (area == "self")
            return true;
        var held = NormalizeAll(scopes);
        // Streamable HTTP posts every MCP call, including reads. The hotel API
        // callbacks still enforce read and write on each hotel area.
        if (area == "mcp")
            return held.Contains(Read(area), StringComparer.Ordinal)
                || held.Contains(Write(area), StringComparer.Ordinal);
        var read = IsRead(method);
        if (held.Contains(Write(area), StringComparer.Ordinal))
            return true;
        return read && held.Contains(Read(area), StringComparer.Ordinal);
    }

    public static bool IsManagementPath(string? path)
        => DeskAccess.Normalize(path).StartsWith("/api/pat", StringComparison.OrdinalIgnoreCase);

    private static bool CanRead(DeskRoleMask mask, string area) => area switch
    {
        "rooms" or "calendar" or "bookings" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.CalendarDisplay),
        "inventory" => mask.Allows(DeskRoleMask.RoomService),
        "ledger" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.Reports),
        "reports" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.Reports),
        "dispatch" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.Reports | DeskRoleMask.Messages),
        "ask" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService | DeskRoleMask.Reports),
        "mcp" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService),
        "access" or "system" or "channels" or "events" or "compliance" => mask.Allows(DeskRoleMask.Administrator),
        "clients" or "tariffs" or "cash" or "documents" or "messages" or "night-audit"
            => mask.Allows(DeskRoleMask.Clerk),
        _ => false
    };

    private static bool CanWrite(DeskRoleMask mask, string area) => area switch
    {
        "rooms" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService),
        "calendar" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService),
        "bookings" => mask.Allows(DeskRoleMask.Clerk),
        "inventory" => mask.Allows(DeskRoleMask.RoomService),
        "ledger" => mask.Allows(DeskRoleMask.Clerk),
        "reports" => false,
        "dispatch" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.Messages),
        "ask" => mask.Allows(DeskRoleMask.Administrator),
        "mcp" => mask.Allows(DeskRoleMask.Clerk | DeskRoleMask.RoomService),
        "access" or "system" or "channels" or "events" or "compliance" => mask.Allows(DeskRoleMask.Administrator),
        "clients" or "tariffs" or "cash" or "documents" or "messages" or "night-audit"
            => mask.Allows(DeskRoleMask.Clerk),
        _ => false
    };

    private static PatArea Area(string id) => new(id, Read(id), Write(id));

    private static bool IsUnder(string path, string prefix)
        => path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsRead(string? method)
        => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
}
