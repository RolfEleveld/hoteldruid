using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public static class TariffManagementEndpoints
{
    public static void Map(WebApplication app)
    {
        // Admin / future Financial Controller: cost, commission, margin, and forecast data.
        app.MapGet("/api/tariffs/cost-profiles", async (ITariffContributionService svc) =>
            Results.Ok(await svc.ListProfilesAsync()))
            .HasRole(DeskRole.Administrator)
            .WithName("ListTariffCostProfiles");

        app.MapGet("/api/tariffs/cost-profiles/suggest-defaults", async (ITariffContributionService svc) =>
            Results.Ok(await svc.SuggestDefaultsAsync()))
            .HasRole(DeskRole.Administrator)
            .WithName("SuggestTariffCostProfileDefaults");

        app.MapPost("/api/tariffs/cost-profiles", async (TariffCostProfileDto dto, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.SaveProfileAsync(dto)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator).WithName("CreateTariffCostProfile");

        app.MapPut("/api/tariffs/cost-profiles/{id}", async (string id, TariffCostProfileDto dto, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.SaveProfileAsync(dto with { Id = id })); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator).WithName("UpdateTariffCostProfile");

        app.MapDelete("/api/tariffs/cost-profiles/{id}", async (string id, ITariffContributionService svc) =>
            await svc.DeleteProfileAsync(id) ? Results.NoContent() : Results.NotFound())
            .HasRole(DeskRole.Administrator)
            .WithName("DeleteTariffCostProfile");

        app.MapGet("/api/tariffs/cost-overrides", async (string? tariffId, ITariffContributionService svc) =>
            Results.Ok(await svc.ListOverridesAsync(tariffId)))
            .HasRole(DeskRole.Administrator)
            .WithName("ListTariffCostOverrides");

        app.MapPost("/api/tariffs/cost-overrides", async (TariffCostOverrideDto dto, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.SaveOverrideAsync(dto)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator).WithName("SaveTariffCostOverride");

        app.MapPut("/api/tariffs/cost-overrides/{id}", async (string id, TariffCostOverrideDto dto, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.SaveOverrideAsync(dto with { Id = id })); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator).WithName("UpdateTariffCostOverride");

        app.MapDelete("/api/tariffs/cost-overrides/{id}", async (string id, ITariffContributionService svc) =>
            await svc.DeleteOverrideAsync(id) ? Results.NoContent() : Results.NotFound())
            .HasRole(DeskRole.Administrator)
            .WithName("DeleteTariffCostOverride");

        app.MapGet("/api/tariffs/channel-commissions", async (ITariffContributionService svc) =>
            Results.Ok(await svc.ListCommissionsAsync()))
            .HasRole(DeskRole.Administrator)
            .WithName("ListTariffChannelCommissions");

        app.MapPost("/api/tariffs/channel-commissions", async (TariffChannelCommissionDto dto, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.SaveCommissionAsync(dto)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator).WithName("CreateTariffChannelCommission");

        app.MapPut("/api/tariffs/channel-commissions/{id}", async (string id, TariffChannelCommissionDto dto, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.SaveCommissionAsync(dto with { Id = id })); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator).WithName("UpdateTariffChannelCommission");

        app.MapDelete("/api/tariffs/channel-commissions/{id}", async (string id, ITariffContributionService svc) =>
            await svc.DeleteCommissionAsync(id) ? Results.NoContent() : Results.NotFound())
            .HasRole(DeskRole.Administrator)
            .WithName("DeleteTariffChannelCommission");

        app.MapPost("/api/tariffs/contribution-preview", async (TariffContributionPreviewRequest request, ITariffContributionService svc) =>
            Results.Ok(await svc.PreviewAsync(request)))
            .HasRole(DeskRole.Administrator)
            .WithName("PreviewTariffContribution");

        // Admin / future Financial Controller: sum contribution, DB I/II, and future growth.
        app.MapGet("/api/tariffs/overview", async (ITariffContributionService svc) =>
            Results.Ok(await svc.OverviewAsync(includeFinancials: true)))
            .HasRole(DeskRole.Administrator)
            .WithName("TariffFinancialOverview");

        app.MapGet("/api/tariffs/{id}/analytics", async (string id, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.AnalyticsAsync(id)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        }).HasRole(DeskRole.Administrator).WithName("TariffAnalytics");

        app.MapGet("/api/tariffs/relationships", async (ITariffContributionService svc) =>
            Results.Ok(await svc.RelationshipsAsync()))
            .HasRole(DeskRole.Administrator, DeskRole.Clerk)
            .WithName("TariffRelationships");

        app.MapGet("/api/tariffs/{id}/relationships", async (string id, ITariffContributionService svc) =>
            Results.Ok(await svc.RelationshipAsync(id)))
            .HasRole(DeskRole.Administrator, DeskRole.Clerk)
            .WithName("TariffRelationship");

        app.MapGet("/api/tariffs/{id}/coverage", async (string id, ITariffContributionService svc) =>
        {
            try { return Results.Ok(await svc.CoverageAsync(id)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        }).HasRole(DeskRole.Administrator, DeskRole.Clerk).WithName("TariffCoverage");

        app.MapPost("/api/tariffs/{id}/roll-forward", async (string id, TariffRollForwardRequest? request, HttpContext http, ITariffContributionService svc) =>
        {
            try
            {
                // Cost-profile copy stays with Admin / future Financial Controller.
                return Results.Ok(await svc.RollForwardAsync(id, request ?? new TariffRollForwardRequest(), IsAdministrator(http)));
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).HasRole(DeskRole.Administrator, DeskRole.Clerk).WithName("RollForwardTariff");
    }

    private static bool IsAdministrator(HttpContext context)
    {
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        if (!DeskAccessGate.Enforced(configuration))
            return true;
        if (context.Items.TryGetValue(DeskAccessMiddleware.RolesItem, out var roles) && roles is IEnumerable<string> list)
            return list.Contains(DeskAccess.Administrator, StringComparer.OrdinalIgnoreCase);
        if (context.Items.TryGetValue(DeskAccessMiddleware.ResolvedItem, out var resolved) && resolved is ResolvedAccess access)
            return access.IsAdministrator;
        return false;
    }
}
