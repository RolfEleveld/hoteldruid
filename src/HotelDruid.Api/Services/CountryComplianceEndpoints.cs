using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Api.Services;

public static class CountryComplianceEndpoints
{
    public static void MapCountryComplianceEndpoints(this WebApplication app)
    {
        // Core compliance discovery endpoints (always registered; do not load disabled pack assemblies)
        app.MapGet("/api/compliance/packs", async (CountryComplianceService service) =>
            Results.Ok(await service.ListPacksAsync()))
            .WithName("ListCompliancePacks");

        app.MapGet("/api/compliance/active-fields", async (string? countryCode, CountryComplianceService service) =>
            Results.Ok(await service.GetActiveGuestFieldsAsync(countryCode)))
            .WithName("GetActiveComplianceGuestFields");

        app.MapGet("/api/compliance/{countryCode}", async (string countryCode, DateOnly? periodFrom, DateOnly? periodTo, CountryComplianceService service) =>
        {
            var status = await service.GetPackStatusAsync(countryCode, periodFrom, periodTo);
            return status is null ? Results.NotFound(new { error = $"Unknown country compliance pack '{countryCode}'." }) : Results.Ok(status);
        }).WithName("GetCompliancePackStatus");

        // Pack-owned execution endpoints (return 404 when the country pack or obligation is disabled)
        app.MapPost("/api/compliance/{countryCode}/obligations/{obligationId}/validate", async (
            string countryCode,
            string obligationId,
            CompliancePeriodRequest? request,
            CountryComplianceService service) =>
        {
            var result = await service.ValidateObligationAsync(countryCode, obligationId, request);
            return result is null
                ? Results.NotFound(new { error = $"Compliance obligation '{obligationId}' for '{countryCode}' is not enabled." })
                : Results.Ok(result);
        }).WithName("ValidateComplianceObligation");

        app.MapPost("/api/compliance/{countryCode}/obligations/{obligationId}/generate", async (
            HttpContext httpContext,
            string countryCode,
            string obligationId,
            CompliancePeriodRequest? request,
            CountryComplianceService service) =>
        {
            try
            {
                var actor = RequestActor.KnownName(httpContext);
                var record = await service.GenerateObligationAsync(countryCode, obligationId, request, actor);
                return record is null
                    ? Results.NotFound(new { error = $"Compliance obligation '{obligationId}' for '{countryCode}' is not enabled." })
                    : Results.Ok(record);
            }
            catch (ComplianceValidationException ex)
            {
                return Results.BadRequest(new
                {
                    error = ex.Message,
                    missingItems = ex.Validation.MissingItems
                });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("GenerateComplianceObligation");

        app.MapGet("/api/compliance/{countryCode}/documents", async (
            string countryCode,
            string? obligationId,
            CountryComplianceService service) =>
        {
            var docs = await service.ListDocumentsAsync(countryCode, obligationId);
            return Results.Ok(docs);
        }).WithName("ListComplianceDocuments");

        app.MapGet("/api/compliance/{countryCode}/documents/{documentId}", async (
            string countryCode,
            string documentId,
            CountryComplianceService service) =>
        {
            var found = await service.GetDocumentAsync(countryCode, documentId);
            if (found is null)
                return Results.NotFound(new { error = $"Compliance document '{documentId}' not found." });

            var (record, content) = found.Value;
            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            return Results.File(bytes, record.ContentType, record.FileName);
        }).WithName("DownloadComplianceDocument");

        app.MapPost("/api/compliance/{countryCode}/run-due", async (
            HttpContext httpContext,
            string countryCode,
            ComplianceRunDueRequest? request,
            CountryComplianceService service) =>
        {
            var actor = RequestActor.KnownName(httpContext);
            var result = await service.RunDueAsync(countryCode, request?.AsOfDate, actor);
            return result is null
                ? Results.NotFound(new { error = $"Compliance pack for '{countryCode}' is not enabled." })
                : Results.Ok(result);
        }).WithName("RunDueComplianceObligations");

        // Runtime date-effective tax rate tables (never hardcoded in code; seeded from ComplianceSeedRates/{CC}.json)
        app.MapGet("/api/compliance/{countryCode}/rates", async (
            string countryCode,
            ComplianceTaxRateService rateService) =>
            Results.Ok(await rateService.ListAsync(countryCode)))
            .WithName("ListComplianceTaxRates");

        app.MapGet("/api/compliance/{countryCode}/rates/export", async (
            string countryCode,
            string? format,
            ComplianceTaxRateService rateService) =>
        {
            var bundle = await rateService.ExportBundleAsync(countryCode);
            if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
            {
                var csv = ComplianceTaxRateResolver.ExportCsv(bundle.Tables);
                return Results.File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8",
                    $"compliance-rates-{bundle.CountryCode.ToLowerInvariant()}-{bundle.ExportedAtUtc:yyyy-MM-dd}.csv");
            }
            var json = System.Text.Json.JsonSerializer.Serialize(bundle, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true });
            return Results.File(System.Text.Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8",
                $"compliance-rates-{bundle.CountryCode.ToLowerInvariant()}-{bundle.ExportedAtUtc:yyyy-MM-dd}.json");
        }).WithName("ExportComplianceTaxRates");

        app.MapGet("/api/compliance/{countryCode}/rates/{municipalityKey}", async (
            string countryCode,
            string municipalityKey,
            DateOnly? asOfDate,
            string? categoryCode,
            ComplianceTaxRateService rateService) =>
        {
            var table = await rateService.GetAsync(countryCode, municipalityKey);
            if (table is null)
                return Results.NotFound(new { error = $"Tax rate table '{municipalityKey}' for '{countryCode}' not found." });
            if (asOfDate.HasValue)
            {
                var resolved = ComplianceTaxRateResolver.Resolve(table, asOfDate.Value, categoryCode);
                return resolved is null
                    ? Results.NotFound(new { error = $"No effective rate on {asOfDate.Value:yyyy-MM-dd} for '{municipalityKey}'." })
                    : Results.Ok(resolved);
            }
            return Results.Ok(table);
        }).WithName("GetComplianceTaxRateTable");

        app.MapPut("/api/compliance/{countryCode}/rates/{municipalityKey}", async (
            string countryCode,
            string municipalityKey,
            ComplianceTaxRateTable table,
            ComplianceTaxRateService rateService) =>
        {
            var (saved, errors) = await rateService.SaveAsync(countryCode, municipalityKey, table);
            return errors.Count > 0 ? Results.BadRequest(new { errors }) : Results.Ok(saved);
        }).WithName("UpsertComplianceTaxRateTable");

        app.MapPost("/api/compliance/{countryCode}/rates/import/preview", async (
            string countryCode,
            ComplianceTaxRateBundle bundle,
            ComplianceTaxRateService rateService) =>
        {
            var preview = await rateService.PreviewImportAsync(countryCode, bundle);
            return preview.IsValid ? Results.Ok(preview) : Results.BadRequest(preview);
        }).WithName("PreviewComplianceTaxRateImport");

        app.MapPost("/api/compliance/{countryCode}/rates/import/apply", async (
            string countryCode,
            ComplianceTaxRateBundle bundle,
            ComplianceTaxRateService rateService) =>
        {
            var result = await rateService.ApplyImportAsync(countryCode, bundle);
            return result.IsValid ? Results.Ok(result) : Results.BadRequest(result);
        }).WithName("ApplyComplianceTaxRateImport");
    }
}
