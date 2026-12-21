namespace HotelDruid.Api.Models;

/// <summary>
/// One caller in collections/access_principals. Keyed by issuer and subject.
/// </summary>
public sealed class AccessPrincipal
{
    public string Id { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Kind { get; set; } = "person";
    public string? Username { get; set; }
    public string? Email { get; set; }
    public bool EmailVerified { get; set; }
    public string? ClientId { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? LastDeniedAt { get; set; }
    public string? LastDeniedPath { get; set; }
    public List<string> Roles { get; set; } = [];
    public List<string> PendingRoles { get; set; } = [];
    public string? BootstrapSource { get; set; }
    public DateTimeOffset? RolesChangedAt { get; set; }
    public string? RolesChangedBy { get; set; }
}

public sealed class AccessBootstrapMarker
{
    public string Subject { get; set; } = "";
    public string Issuer { get; set; } = "";
    public DateTimeOffset GrantedAt { get; set; }
}

public sealed class CallerIdentity
{
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Kind { get; set; } = "person";
    public string? Username { get; set; }
    public string? Email { get; set; }
    public bool EmailVerified { get; set; }
    public string? ClientId { get; set; }
}

public sealed class ResolvedAccess
{
    public AccessPrincipal Principal { get; set; } = new();
    public List<string> Roles { get; set; } = [];
    public List<string> Claims { get; set; } = [];
    public HotelDruid.Shared.DeskRoleMask Mask { get; set; }
    public bool IsAdministrator { get; set; }
    public bool Pending { get; set; }
}
