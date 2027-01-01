using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HotelDruid.Api.Services;

/// <summary>
/// Admin-only GDPR privacy API endpoints under /api/privacy.
/// Every route is automatically exposed in MCP under the "privacy" area.
/// </summary>
public static class PrivacyEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/privacy/subjects", async (PrivacyService privacy, string? q) =>
        {
            var matches = await privacy.FindSubjectsAsync(q ?? "");
            return Results.Ok(matches);
        });

        app.MapGet("/api/privacy/subjects/{subjectId}/data-map", async (PrivacyService privacy, string subjectId) =>
        {
            var map = await privacy.BuildDataMapAsync(subjectId);
            return map is null ? Results.NotFound(new { error = "Data subject not found." }) : Results.Ok(map);
        });

        app.MapGet("/api/privacy/subjects/{subjectId}/export", async (
            PrivacyService privacy,
            HttpContext http,
            string subjectId,
            string? format,
            bool? recordRequest) =>
        {
            var actor = ResolveActor(http);
            var shouldRecord = recordRequest ?? true;
            var normalizedFormat = (format ?? "json").Trim().ToLowerInvariant();
            if (normalizedFormat == "csv")
            {
                var zip = await privacy.ExportCsvZipAsync(subjectId, actor, shouldRecord);
                if (zip is null)
                    return Results.NotFound(new { error = "Data subject not found." });
                return Results.File(zip.Bytes, "application/zip", zip.FileName);
            }

            if (normalizedFormat == "json")
            {
                var json = await privacy.ExportJsonAsync(subjectId, actor, shouldRecord);
                if (json is null)
                    return Results.NotFound(new { error = "Data subject not found." });
                return Results.File(json.Bytes, "application/json; charset=utf-8", json.FileName);
            }

            return Results.BadRequest(new { error = "Format must be 'json' or 'csv'." });
        });

        app.MapPost("/api/privacy/subjects/{subjectId}/rectify", async (
            PrivacyService privacy,
            HttpContext http,
            string subjectId,
            PrivacyRectifyRequest request) =>
        {
            try
            {
                var result = await privacy.RectifyAsync(subjectId, request, ResolveActor(http));
                return result is null ? Results.NotFound(new { error = "Data subject not found." }) : Results.Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/privacy/subjects/{subjectId}/erase/preview", async (PrivacyService privacy, string subjectId) =>
        {
            var preview = await privacy.PreviewEraseAsync(subjectId);
            return preview is null ? Results.NotFound(new { error = "Data subject not found." }) : Results.Ok(preview);
        });

        app.MapPost("/api/privacy/subjects/{subjectId}/erase", async (
            PrivacyService privacy,
            HttpContext http,
            string subjectId,
            PrivacyEraseRequest request) =>
        {
            if (request is null || !request.Confirm)
                return Results.BadRequest(new { error = "Explicit confirmation (confirm=true) is required to execute erasure." });

            try
            {
                var result = await privacy.EraseAsync(subjectId, request, ResolveActor(http));
                return result is null ? Results.NotFound(new { error = "Data subject not found." }) : Results.Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/privacy/requests", async (PrivacyService privacy, string? status, string? type) =>
        {
            var list = await privacy.ListRequestsAsync(status, type);
            return Results.Ok(list);
        });

        app.MapPost("/api/privacy/requests", async (
            PrivacyService privacy,
            HttpContext http,
            PrivacyRequestCreateDto request) =>
        {
            try
            {
                var created = await privacy.CreateRequestAsync(request, ResolveActor(http));
                return Results.Created($"/api/privacy/requests/{created.Id}", created);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPut("/api/privacy/requests/{id}", async (
            PrivacyService privacy,
            HttpContext http,
            string id,
            PrivacyRequestUpdateDto request) =>
        {
            try
            {
                var updated = await privacy.UpdateRequestAsync(id, request, ResolveActor(http));
                return updated is null ? Results.NotFound(new { error = "Privacy request not found." }) : Results.Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/privacy/retention-rules", async (PrivacyService privacy) =>
        {
            var overview = await privacy.GetRetentionOverviewAsync();
            return Results.Ok(overview);
        });

        app.MapPut("/api/privacy/retention-rules", async (PrivacyService privacy, PrivacySettingsDto settings) =>
        {
            try
            {
                return Results.Ok(await privacy.SaveRetentionSettingsAsync(settings));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }

    private static string ResolveActor(HttpContext http)
        => http.User?.Identity?.Name
           ?? http.Request.Headers["X-Desk-User"].FirstOrDefault()
           ?? "admin";
}
