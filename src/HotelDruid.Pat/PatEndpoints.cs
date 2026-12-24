using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HotelDruid.Pat;

public static class PatEndpoints
{
    public static void Map(IEndpointRouteBuilder app, Func<HttpContext, PatOwner?> currentOwner, Func<HttpContext, bool> isAdministrator)
    {
        app.MapGet("/api/pat/status", async (PatService pats) =>
        {
            var allowed = await pats.FeatureAllowedAsync();
            return Results.Ok(new
            {
                allowed,
                scopes = PatScopes.All,
                areas = PatScopes.Areas
            });
        });

        app.MapGet("/api/pat/tokens", async (HttpContext context, PatService pats) =>
        {
            var owner = currentOwner(context);
            if (owner is null)
                return Results.Unauthorized();
            if (!await pats.FeatureAllowedAsync())
                return Results.Ok(Array.Empty<PatPublic>());
            return Results.Ok(await pats.ListOwnAsync(owner.Id));
        });

        app.MapGet("/api/pat/scopes", (HttpContext context) =>
        {
            var owner = currentOwner(context);
            if (owner is null)
                return Results.Unauthorized();
            return Results.Ok(PatScopes.AllowedFor(owner.Roles));
        });

        app.MapPost("/api/pat/tokens", async (HttpContext context, PatWriteRequest request, PatService pats) =>
        {
            var owner = currentOwner(context);
            if (owner is null)
                return Results.Unauthorized();
            var (created, error) = await pats.CreateAsync(owner, request);
            return error is null ? Results.Ok(created) : Error(error);
        });

        app.MapPut("/api/pat/tokens/{id}", async (string id, HttpContext context, PatWriteRequest request, PatService pats) =>
        {
            var owner = currentOwner(context);
            if (owner is null)
                return Results.Unauthorized();
            var (record, error) = await pats.UpdateOwnAsync(owner, id, request);
            return error is null ? Results.Ok(record) : Error(error);
        });

        app.MapDelete("/api/pat/tokens/{id}", async (string id, HttpContext context, PatService pats) =>
        {
            var owner = currentOwner(context);
            if (owner is null)
                return Results.Unauthorized();
            var (ok, error) = await pats.RevokeOwnAsync(owner.Id, id);
            return ok ? Results.NoContent() : Error(error ?? "not-found");
        });

        app.MapPost("/api/pat/tokens/revoke-all", async (HttpContext context, PatService pats) =>
        {
            var owner = currentOwner(context);
            if (owner is null)
                return Results.Unauthorized();
            var count = await pats.RevokeAllOwnAsync(owner.Id);
            return Results.Ok(new { revoked = count });
        });

        app.MapPost("/api/access/principals/{id}/tokens/revoke-all", async (string id, HttpContext context, PatService pats) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var count = await pats.RevokeAllOwnAsync(id);
            return Results.Ok(new { revoked = count });
        });
    }

    private static IResult Error(string error) => error switch
    {
        "not-found" => Results.NotFound(new { error }),
        "feature-off" => Results.Conflict(new { error }),
        "revoked" => Results.Conflict(new { error }),
        _ => Results.BadRequest(new { error })
    };
}
