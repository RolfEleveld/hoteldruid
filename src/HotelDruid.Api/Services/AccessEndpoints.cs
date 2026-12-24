using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public static class AccessEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/me", (HttpContext context, IConfiguration configuration) =>
        {
            if (context.Items[DeskAccessMiddleware.ResolvedItem] is ResolvedAccess fromPat
                && context.Items[HotelDruid.Pat.PatLimits.UsedItem] is true)
            {
                return Results.Ok(ToProfile(fromPat, DeskAccessGate.Enforced(configuration)));
            }

            if (!DeskAccessGate.Enforced(configuration))
            {
                return Results.Ok(OpenProfile());
            }

            if (context.Items[DeskAccessMiddleware.ResolvedItem] is not ResolvedAccess resolved)
                return Results.Unauthorized();

            return Results.Ok(ToProfile(resolved, enforced: true));
        }).SignedIn().WithName("GetMe");

        var access = app.MapGroup("/api/access").HasRole(DeskRole.Administrator);

        access.MapGet("/principals", async (AccessDirectory directory) =>
        {
            var rows = await directory.ListAsync();
            return Results.Ok(rows.Select(ToListItem).ToList());
        }).WithName("ListAccessPrincipals");

        access.MapGet("/principals/{id}", async (string id, AccessDirectory directory) =>
        {
            var row = await directory.GetAsync(id);
            return row is null ? Results.NotFound() : Results.Ok(ToListItem(row));
        }).WithName("GetAccessPrincipal");

        access.MapPut("/principals/{id}/roles", async (
            string id,
            RoleWriteRequest request,
            AccessDirectory directory,
            HotelDruid.Pat.PatService pats,
            HttpContext context) =>
        {
            var changedBy = RequestActor.KnownName(context);
            var (principal, error) = await directory.ReplaceRolesAsync(id, request.Roles, changedBy);
            if (error == "not-found")
                return Results.NotFound();
            if (error == "last-admin")
                return Results.Conflict(new { error = "last-admin", message = "The last administrator cannot be removed." });
            if (error == "environment-admin")
                return Results.Conflict(new { error = "environment-admin", message = "The environment grants administrator on every request." });
            await pats.ExpireExceedingAsync(principal!.Id, principal.Roles);
            return Results.Ok(ToListItem(principal));
        }).WithName("ReplaceAccessRoles");

        access.MapDelete("/principals/{id}", async (string id, AccessDirectory directory, HotelDruid.Pat.PatService pats) =>
        {
            var (deleted, error) = await directory.ForgetAsync(id);
            if (error == "not-found")
                return Results.NotFound();
            if (error == "has-roles")
                return Results.Conflict(new { error = "has-roles", message = "Only a caller with no roles can be forgotten." });
            if (deleted)
                await pats.ExpireAllAsync(id, "user-removed");
            return deleted ? Results.NoContent() : Results.NotFound();
        }).WithName("ForgetAccessPrincipal");

        access.MapGet("/roles", () => Results.Ok(DeskRoles.BuiltIn)).WithName("ListAccessRoles");
    }

    public static MeProfile OpenProfile() => new()
    {
        Enforced = false,
        Kind = "person",
        Roles = [DeskAccess.Administrator],
        Claims = DeskClaims.All.ToList(),
        IsAdministrator = true,
        IsBootstrapAdmin = false,
        Pending = false
    };

    public static MeProfile ToProfile(ResolvedAccess resolved, bool enforced) => new()
    {
        Enforced = enforced,
        Issuer = resolved.Principal.Issuer,
        Subject = resolved.Principal.Subject,
        Kind = resolved.Principal.Kind,
        Username = resolved.Principal.Username,
        Email = resolved.Principal.Email,
        ClientId = resolved.Principal.ClientId,
        Roles = resolved.Roles,
        Claims = resolved.Claims,
        IsAdministrator = resolved.IsAdministrator,
        IsBootstrapAdmin = !string.IsNullOrWhiteSpace(resolved.Principal.BootstrapSource),
        BootstrapSource = resolved.Principal.BootstrapSource,
        Pending = resolved.Pending
    };

    public static object ToListItem(AccessPrincipal row) => new
    {
        row.Id,
        row.Issuer,
        row.Subject,
        row.Kind,
        row.Username,
        row.Email,
        row.EmailVerified,
        row.ClientId,
        row.FirstSeenAt,
        row.LastSeenAt,
        row.LastDeniedAt,
        row.LastDeniedPath,
        row.Roles,
        row.PendingRoles,
        row.BootstrapSource,
        row.RolesChangedAt,
        row.RolesChangedBy,
        Status = StatusOf(row)
    };

    public static string StatusOf(AccessPrincipal row)
    {
        if (string.Equals(row.BootstrapSource, "env", StringComparison.OrdinalIgnoreCase))
            return "Admin (environment)";
        if (string.Equals(row.BootstrapSource, "first-user", StringComparison.OrdinalIgnoreCase))
            return "Admin (first user)";
        if (row.Roles.Count == 0)
            return "Pending";
        return "Active";
    }

    public sealed class RoleWriteRequest
    {
        public List<string> Roles { get; set; } = [];
    }
}
