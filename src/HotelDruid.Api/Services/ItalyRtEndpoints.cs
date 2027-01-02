using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Api.Services;

public static class ItalyRtEndpoints
{
    public static void MapItalyRtEndpoints(this WebApplication app)
    {
        app.MapGet("/api/compliance/it/rt/status", async (ItalyRtService service) =>
        {
            var status = await service.GetStatusAsync();
            return status is null
                ? Results.NotFound(new { error = "Italy RT device support is not enabled." })
                : Results.Ok(status);
        }).WithName("GetItalyRtStatus");

        app.MapPut("/api/compliance/it/rt/credentials", async (
            RtCredentialsUpdateRequest request,
            ItalyRtService service) =>
        {
            var hasPassword = await service.UpdateCredentialsAsync(request);
            return hasPassword is null
                ? Results.NotFound(new { error = "Italy RT device support is not enabled." })
                : Results.Ok(new { hasAuthPassword = hasPassword.Value });
        }).HasRole(DeskRole.Administrator).WithName("UpdateItalyRtCredentials");

        app.MapPost("/api/compliance/it/rt/probe", async (
            HttpContext httpContext,
            ItalyRtService service,
            CancellationToken ct) =>
            await ExecuteRtActionAsync(() => service.ProbeStatusAsync(RequestActor.KnownName(httpContext), ct)))
            .HasRole(DeskRole.Administrator).WithName("ProbeItalyRtStatus");

        app.MapPost("/api/compliance/it/rt/test-print", async (
            HttpContext httpContext,
            ItalyRtService service,
            CancellationToken ct) =>
            await ExecuteRtActionAsync(() => service.TestPrintAsync(RequestActor.KnownName(httpContext), ct)))
            .HasRole(DeskRole.Administrator).WithName("SendItalyRtTestPrint");

        app.MapPost("/api/compliance/it/rt/receipts", async (
            HttpContext httpContext,
            RtSaleRequest request,
            ItalyRtService service,
            CancellationToken ct) =>
            await ExecuteRtActionAsync(() => service.IssueReceiptAsync(request, RequestActor.KnownName(httpContext), ct)))
            .WithName("IssueItalyRtReceipt");

        app.MapGet("/api/compliance/it/rt/receipts", async (
            string? bookingId,
            ItalyRtService service) =>
        {
            var list = await service.ListReceiptsAsync(bookingId);
            return list is null
                ? Results.NotFound(new { error = "Italy RT device support is not enabled." })
                : Results.Ok(list);
        }).WithName("ListItalyRtReceipts");

        app.MapGet("/api/compliance/it/rt/receipts/by-payment/{paymentJournalId}", async (
            string paymentJournalId,
            ItalyRtService service) =>
        {
            var status = await service.GetStatusAsync();
            if (status is null)
                return Results.NotFound(new { error = "Italy RT device support is not enabled." });
            var rec = await service.GetReceiptByPaymentJournalIdAsync(paymentJournalId);
            return rec is null
                ? Results.NotFound(new { error = $"No Italy RT receipt found for payment '{paymentJournalId}'." })
                : Results.Ok(rec);
        }).WithName("GetItalyRtReceiptByPayment");

        app.MapPost("/api/compliance/it/rt/annulments", async (
            HttpContext httpContext,
            RtAnnulmentRequest request,
            ItalyRtService service,
            CancellationToken ct) =>
            await ExecuteRtActionAsync(() => service.IssueAnnulmentAsync(request, RequestActor.KnownName(httpContext), ct)))
            .WithName("IssueItalyRtAnnulment");

        app.MapPost("/api/compliance/it/rt/z-report", async (
            HttpContext httpContext,
            RtZReportRequest? request,
            ItalyRtService service,
            CancellationToken ct) =>
            await ExecuteRtActionAsync(() => service.RunZReportAsync(request, RequestActor.KnownName(httpContext), ct)))
            .HasRole(DeskRole.Administrator).WithName("RunItalyRtZReport");

        app.MapPost("/api/compliance/it/rt/relay/{relayId}/complete", async (
            HttpContext httpContext,
            string relayId,
            RtBrowserRelayCompleteRequest request,
            ItalyRtService service) =>
            await ExecuteRtActionAsync(() => service.CompleteBrowserRelayAsync(relayId, request, RequestActor.KnownName(httpContext))))
            .WithName("CompleteItalyRtBrowserRelay");
    }

    private static async Task<IResult> ExecuteRtActionAsync(Func<Task<RtActionResponse?>> action)
    {
        try
        {
            var result = await action();
            return result is null
                ? Results.NotFound(new { error = "Italy RT device support is not enabled." })
                : Results.Ok(result);
        }
        catch (ComplianceValidationException ex)
        {
            return Results.BadRequest(new
            {
                error = ex.Message,
                missingItems = ex.Validation.MissingItems
            });
        }
        catch (RtOperationNotSupportedException ex)
        {
            return Results.BadRequest(new
            {
                error = ex.Message,
                brand = ex.Brand,
                operation = ex.Operation,
                unsupported = true
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }
}
