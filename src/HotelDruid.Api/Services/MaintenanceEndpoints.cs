using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HotelDruid.Api.Services;

/// <summary>
/// Admin-only data maintenance and retention cleanup API endpoints under /api/maintenance.
/// Every route is automatically exposed in MCP under the "maintenance" area.
/// </summary>
public static class MaintenanceEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/maintenance/preview", async (
            DataMaintenanceService maintenance,
            bool? includeRetention,
            bool? includeIndexAndCacheValidation) =>
        {
            var preview = await maintenance.PreviewAsync(
                includeRetention ?? true,
                includeIndexAndCacheValidation ?? true);
            return Results.Ok(preview);
        });

        app.MapPost("/api/maintenance/run", async (
            DataMaintenanceService maintenance,
            HttpContext http,
            MaintenanceRunRequest? request) =>
        {
            try
            {
                var req = request ?? new MaintenanceRunRequest();
                var result = await maintenance.RunAsync(req, ResolveActor(http), MaintenanceTrigger.Api);
                return Results.Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/maintenance/runs", async (DataMaintenanceService maintenance, int? limit) =>
        {
            var runs = await maintenance.ListRunsAsync(limit ?? 50);
            return Results.Ok(runs);
        });

        app.MapGet("/api/maintenance/checkpoints", async (DataMaintenanceService maintenance, bool? includeCompleted) =>
        {
            var checkpoints = await maintenance.ListCheckpointsAsync(includeCompleted ?? false);
            return Results.Ok(checkpoints);
        });

        app.MapPost("/api/maintenance/indexes/validate", async (
            DataMaintenanceService maintenance,
            bool? repair) =>
        {
            var report = await maintenance.ValidateIndexesAndCachesAsync(repair ?? false);
            return Results.Ok(report);
        });
    }

    private static string ResolveActor(HttpContext http)
        => http.User?.Identity?.Name
           ?? http.Request.Headers["X-Desk-User"].FirstOrDefault()
           ?? "admin";
}
