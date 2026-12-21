namespace HotelDruid.Shared;

/// <summary>
/// Declares the roles that may open a route group or endpoint.
/// The caller needs any one of them. Administrator always passes.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Delegate, AllowMultiple = false, Inherited = true)]
public sealed class HasRoleAttribute : Attribute
{
    public HasRoleAttribute(params DeskRole[] roles)
    {
        Roles = roles ?? [];
        Mask = DeskRoleMaskExtensions.FromRoles(Roles);
    }

    public DeskRole[] Roles { get; }
    public DeskRoleMask Mask { get; }
}

/// <summary>
/// Endpoint metadata written by <see cref="HasRoleAttribute"/> or <c>.HasRole(...)</c>.
/// </summary>
public sealed class HasRoleMetadata
{
    public HasRoleMetadata(DeskRoleMask mask, bool signedInOnly = false)
    {
        Mask = signedInOnly ? mask | DeskRoleMask.AnySignedIn : mask;
        SignedInOnly = signedInOnly;
    }

    public DeskRoleMask Mask { get; }
    public bool SignedInOnly { get; }
}
