using System.Security.Claims;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Pat;

/// <summary>
/// Accepts a PAT on the hotel API as Basic :PAT, and on /mcp as Bearer PAT.
/// A valid token becomes the owner's current roles, limited later by the token scopes.
/// </summary>
public sealed class PatAccessMiddleware
{
    public const string ResolvedItem = "HotelDruid.ResolvedAccess";
    public const string ClaimsItem = "HotelDruid.AccessClaims";
    public const string RolesItem = "HotelDruid.AccessRoles";

    private readonly RequestDelegate _next;

    public PatAccessMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, PatService pats)
    {
        var presented = PatCredential.Read(context.Request);
        if (presented is null)
        {
            await _next(context);
            return;
        }

        var mcp = PatCredential.IsMcp(context.Request.Path);
        if (presented.Scheme == "Bearer")
        {
            if (!mcp)
            {
                await _next(context);
                return;
            }
            if (PatSecret.LooksLikeJwt(presented.Secret))
            {
                await _next(context);
                return;
            }
        }
        else if (presented.Scheme == "Basic" && mcp)
        {
            await Refuse(context, "mcp-bearer-required");
            return;
        }

        var (record, owner, error) = await pats.AuthenticateAsync(presented.Secret);
        if (error is not null || record is null || owner is null)
        {
            await Refuse(context, error ?? "invalid");
            return;
        }

        if (PatScopes.IsManagementPath(context.Request.Path))
        {
            await Refuse(context, "pat-cannot-manage");
            return;
        }

        var identity = new ClaimsIdentity("Pat", "preferred_username", ClaimTypes.Role);
        identity.AddClaim(new Claim("iss", owner.Issuer));
        identity.AddClaim(new Claim("sub", owner.Subject));
        identity.AddClaim(new Claim("preferred_username", owner.Username ?? owner.Subject));
        foreach (var role in owner.Roles)
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        context.User = new ClaimsPrincipal(identity);

        var roles = owner.Roles.ToList();
        var claims = DeskRoles.ClaimsOf(roles).ToList();
        context.Items[PatLimits.SecretItem] = presented.Secret;
        context.Items[PatLimits.UsedItem] = true;
        context.Items[PatLimits.RecordItem] = record;
        context.Items[ResolvedItem] = new PatResolvedAccess
        {
            Owner = owner,
            Roles = roles,
            Claims = claims,
            Mask = DeskRoleMaskExtensions.ToMask(roles),
            IsAdministrator = roles.Contains(DeskAccess.Administrator, StringComparer.OrdinalIgnoreCase),
            Scopes = record.Scopes.ToList()
        };
        context.Items[ClaimsItem] = claims;
        context.Items[RolesItem] = roles;

        await _next(context);
    }

    private static async Task Refuse(HttpContext context, string error)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = PatCredential.IsMcp(context.Request.Path)
            ? "Bearer realm=\"HotelDruid\""
            : "Basic realm=\"HotelDruid\"";
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { error });
    }
}

public sealed class PatResolvedAccess
{
    public PatOwner Owner { get; set; } = new();
    public List<string> Roles { get; set; } = [];
    public List<string> Claims { get; set; } = [];
    public DeskRoleMask Mask { get; set; }
    public bool IsAdministrator { get; set; }
    public List<string> Scopes { get; set; } = [];
}
