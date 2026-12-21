namespace HotelDruid.Shared;

/// <summary>
/// Fine-grained claims derived from hotel roles. A UI reads these from GET /api/me.
/// The API still authorizes by role on the route tree.
/// </summary>
public static class DeskClaims
{
    public const string DeskHome = "desk:home";
    public const string ProfileSelf = "profile:self";
    public const string RoomsRead = "rooms:read";
    public const string RoomsHousekeeping = "rooms:housekeeping";
    public const string RoomsManage = "rooms:manage";
    public const string CalendarRead = "calendar:read";
    public const string CalendarExport = "calendar:export";
    public const string BookingsRead = "bookings:read";
    public const string BookingsWrite = "bookings:write";
    public const string BookingsDelete = "bookings:delete";
    public const string ClientsRead = "clients:read";
    public const string ClientsWrite = "clients:write";
    public const string TariffsRead = "tariffs:read";
    public const string TariffsWrite = "tariffs:write";
    public const string BookingCostsRead = "booking-costs:read";
    public const string BookingCostsWrite = "booking-costs:write";
    public const string CashRead = "cash:read";
    public const string CashWrite = "cash:write";
    public const string LedgerRead = "ledger:read";
    public const string LedgerWrite = "ledger:write";
    public const string NightAuditRead = "night-audit:read";
    public const string NightAuditSign = "night-audit:sign";
    public const string ReportsRead = "reports:read";
    public const string DocumentsRead = "documents:read";
    public const string DocumentsWrite = "documents:write";
    public const string MessagesRead = "messages:read";
    public const string MessagesWrite = "messages:write";
    public const string MessagesRelay = "messages:relay";
    public const string InventoryRead = "inventory:read";
    public const string InventoryWrite = "inventory:write";
    public const string AskQuery = "ask:query";
    public const string AskConfigure = "ask:configure";
    public const string McpUse = "mcp:use";
    public const string RegisterManage = "register:manage";
    public const string AdminAccess = "admin:access";
    public const string AdminSystem = "admin:system";

    public static readonly string[] All =
    [
        DeskHome, ProfileSelf, RoomsRead, RoomsHousekeeping, RoomsManage,
        CalendarRead, CalendarExport, BookingsRead, BookingsWrite, BookingsDelete,
        ClientsRead, ClientsWrite, TariffsRead, TariffsWrite, BookingCostsRead, BookingCostsWrite,
        CashRead, CashWrite, LedgerRead, LedgerWrite, NightAuditRead, NightAuditSign,
        ReportsRead, DocumentsRead, DocumentsWrite, MessagesRead, MessagesWrite, MessagesRelay,
        InventoryRead, InventoryWrite, AskQuery, AskConfigure, McpUse, RegisterManage,
        AdminAccess, AdminSystem
    ];
}
