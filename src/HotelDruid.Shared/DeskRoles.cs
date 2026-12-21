namespace HotelDruid.Shared;

public sealed record RoleDefinition(string Name, string Description, IReadOnlyList<string> Claims, bool BuiltIn);

/// <summary>
/// Built-in roles live in code so a desk never depends on a seeded file.
/// </summary>
public static class DeskRoles
{
    public const string CalendarDisplay = "calendar-display";

    public static readonly RoleDefinition Administrator = new(
        DeskAccess.Administrator,
        "The whole hotel, including setup and access.",
        DeskClaims.All,
        true);

    public static readonly RoleDefinition Clerk = new(
        DeskAccess.Clerk,
        "Reservations, guests, arrivals, stays, the cashier, and reports.",
        [
            DeskClaims.DeskHome, DeskClaims.ProfileSelf, DeskClaims.RoomsRead, DeskClaims.RoomsHousekeeping,
            DeskClaims.RoomsManage, DeskClaims.CalendarRead, DeskClaims.CalendarExport, DeskClaims.BookingsRead,
            DeskClaims.BookingsWrite, DeskClaims.BookingsDelete, DeskClaims.ClientsRead, DeskClaims.ClientsWrite,
            DeskClaims.TariffsRead, DeskClaims.TariffsWrite, DeskClaims.BookingCostsRead, DeskClaims.BookingCostsWrite,
            DeskClaims.CashRead, DeskClaims.CashWrite, DeskClaims.LedgerRead, DeskClaims.LedgerWrite,
            DeskClaims.NightAuditRead, DeskClaims.NightAuditSign, DeskClaims.ReportsRead, DeskClaims.DocumentsRead,
            DeskClaims.DocumentsWrite, DeskClaims.MessagesRead, DeskClaims.MessagesWrite, DeskClaims.MessagesRelay,
            DeskClaims.AskQuery, DeskClaims.McpUse
        ],
        true);

    public static readonly RoleDefinition RoomService = new(
        DeskAccess.RoomService,
        "Read stays and the calendar, change room condition, keep inventory.",
        [
            DeskClaims.DeskHome, DeskClaims.ProfileSelf, DeskClaims.RoomsRead, DeskClaims.RoomsHousekeeping,
            DeskClaims.CalendarRead, DeskClaims.CalendarExport, DeskClaims.BookingsRead, DeskClaims.InventoryRead,
            DeskClaims.InventoryWrite, DeskClaims.AskQuery, DeskClaims.McpUse
        ],
        true);

    public static readonly RoleDefinition Reports = new(
        DeskAccess.Reports,
        "Reports and ledger reads only.",
        [DeskClaims.ProfileSelf, DeskClaims.ReportsRead, DeskClaims.LedgerRead, DeskClaims.AskQuery],
        true);

    public static readonly RoleDefinition Messages = new(
        DeskAccess.Messages,
        "The batch inbox, the outbox, and the message cursor.",
        [DeskClaims.MessagesRelay],
        true);

    public static readonly RoleDefinition CalendarDisplayRole = new(
        CalendarDisplay,
        "A display that reads the calendar, rooms, and stays.",
        [DeskClaims.CalendarRead, DeskClaims.RoomsRead, DeskClaims.BookingsRead],
        true);

    public static readonly IReadOnlyList<RoleDefinition> BuiltIn =
    [
        Administrator, Clerk, RoomService, Reports, Messages, CalendarDisplayRole
    ];

    public static RoleDefinition? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        foreach (var role in BuiltIn)
        {
            if (string.Equals(role.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                return role;
        }
        return null;
    }

    public static IReadOnlyList<string> ClaimsOf(IEnumerable<string>? roles)
    {
        var claims = new HashSet<string>(StringComparer.Ordinal);
        if (roles is null)
            return [];
        foreach (var name in roles)
        {
            var role = Find(name);
            if (role is null)
                continue;
            foreach (var claim in role.Claims)
                claims.Add(claim);
        }
        return claims.OrderBy(claim => claim, StringComparer.Ordinal).ToArray();
    }

    public static bool IsKnown(string? name) => Find(name) is not null;
}
