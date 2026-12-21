namespace HotelDruid.Shared;

/// <summary>
/// Built-in hotel roles. A caller may hold several. Administrator is every role.
/// </summary>
public enum DeskRole
{
    Administrator = 0,
    Clerk = 1,
    RoomService = 2,
    Reports = 3,
    Messages = 4,
    CalendarDisplay = 5
}

/// <summary>
/// Compact role set used on the request path. A check is one bitwise AND.
/// </summary>
[Flags]
public enum DeskRoleMask
{
    None = 0,
    Administrator = 1 << 0,
    Clerk = 1 << 1,
    RoomService = 1 << 2,
    Reports = 1 << 3,
    Messages = 1 << 4,
    CalendarDisplay = 1 << 5,
    AnySignedIn = 1 << 30
}

public static class DeskRoleMaskExtensions
{
    public static DeskRoleMask ToMask(this DeskRole role) => role switch
    {
        DeskRole.Administrator => DeskRoleMask.Administrator,
        DeskRole.Clerk => DeskRoleMask.Clerk,
        DeskRole.RoomService => DeskRoleMask.RoomService,
        DeskRole.Reports => DeskRoleMask.Reports,
        DeskRole.Messages => DeskRoleMask.Messages,
        DeskRole.CalendarDisplay => DeskRoleMask.CalendarDisplay,
        _ => DeskRoleMask.None
    };

    public static DeskRoleMask ToMask(IEnumerable<string>? roles)
    {
        var mask = DeskRoleMask.None;
        if (roles is null)
            return mask;
        foreach (var role in roles)
            mask |= FromName(role);
        return mask;
    }

    public static DeskRoleMask FromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return DeskRoleMask.None;
        return name.Trim().ToLowerInvariant() switch
        {
            DeskAccess.Administrator => DeskRoleMask.Administrator,
            DeskAccess.Clerk => DeskRoleMask.Clerk,
            DeskAccess.RoomService => DeskRoleMask.RoomService,
            DeskAccess.Reports => DeskRoleMask.Reports,
            DeskAccess.Messages => DeskRoleMask.Messages,
            DeskRoles.CalendarDisplay => DeskRoleMask.CalendarDisplay,
            _ => DeskRoleMask.None
        };
    }

    public static DeskRoleMask FromRoles(params DeskRole[] roles)
    {
        var mask = DeskRoleMask.None;
        foreach (var role in roles)
            mask |= role.ToMask();
        return mask;
    }

    public static bool Allows(this DeskRoleMask held, DeskRoleMask required)
    {
        if ((held & DeskRoleMask.Administrator) != 0)
            return true;
        if ((required & DeskRoleMask.AnySignedIn) != 0)
            return true;
        return (held & required) != 0;
    }

    public static IReadOnlyList<string> Names(this DeskRoleMask mask)
    {
        var names = new List<string>(6);
        if ((mask & DeskRoleMask.Administrator) != 0) names.Add(DeskAccess.Administrator);
        if ((mask & DeskRoleMask.Clerk) != 0) names.Add(DeskAccess.Clerk);
        if ((mask & DeskRoleMask.RoomService) != 0) names.Add(DeskAccess.RoomService);
        if ((mask & DeskRoleMask.Reports) != 0) names.Add(DeskAccess.Reports);
        if ((mask & DeskRoleMask.Messages) != 0) names.Add(DeskAccess.Messages);
        if ((mask & DeskRoleMask.CalendarDisplay) != 0) names.Add(DeskRoles.CalendarDisplay);
        return names;
    }
}
