namespace HotelDruid.Shared;

/// <summary>
/// GET /api/me. Any UI can show or hide actions from Roles and Claims.
/// </summary>
public sealed class MeProfile
{
    public bool Enforced { get; set; }
    public string? Issuer { get; set; }
    public string? Subject { get; set; }
    public string? Kind { get; set; }
    public string? Username { get; set; }
    public string? Email { get; set; }
    public string? ClientId { get; set; }
    public List<string> Roles { get; set; } = [];
    public List<string> Claims { get; set; } = [];
    public bool IsAdministrator { get; set; }
    public bool IsBootstrapAdmin { get; set; }
    public string? BootstrapSource { get; set; }
    public bool Pending { get; set; }
}
