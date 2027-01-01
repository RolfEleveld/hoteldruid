using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HotelDruid.Api.Services;

/// <summary>
/// Admin-only publish/subscribe integration API endpoints under /api/events.
/// Every route is automatically exposed in MCP under the "events" area.
/// </summary>
public static class IntegrationEventEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/events/types", async (IntegrationEventService events, CancellationToken ct) =>
        {
            var types = await events.ListEventTypesAsync(ct);
            return Results.Ok(types);
        }).WithName("ListEventTypes");

        app.MapGet("/api/events/formats", (IntegrationEventService events) =>
        {
            return Results.Ok(events.ListFormats());
        }).WithName("ListEventFormats");

        app.MapGet("/api/events", async (
            IntegrationEventService events,
            string? type,
            DateTime? since,
            DateTime? until,
            string? direction,
            string? format,
            int? limit,
            CancellationToken ct) =>
        {
            var formatter = events.ResolveFormatter(format);
            if (formatter is null)
            {
                var supported = string.Join(", ", events.ListFormats().Select(f => f.Format));
                return Results.BadRequest(new { error = $"Unsupported event format '{format}'. Supported formats: {supported}." });
            }

            var list = await events.QueryEventsAsync(type, since, until, direction, limit ?? 100, ct);
            var formatted = formatter.FormatBatch(list);
            return Results.Content(formatted, formatter.ContentType);
        }).WithName("QueryEvents");

        app.MapGet("/api/events/{id}", async (
            string id,
            string? format,
            IntegrationEventService events) =>
        {
            var formatter = events.ResolveFormatter(format);
            if (formatter is null)
            {
                var supported = string.Join(", ", events.ListFormats().Select(f => f.Format));
                return Results.BadRequest(new { error = $"Unsupported event format '{format}'. Supported formats: {supported}." });
            }

            var ev = await events.GetEventAsync(id);
            if (ev is null)
                return Results.NotFound();

            return Results.Content(formatter.FormatSingle(ev), formatter.ContentType);
        }).WithName("GetEvent");

        app.MapPost("/api/events/inbound", async (
            InboundEventRequest request,
            IntegrationEventService events,
            HttpContext http,
            CancellationToken ct) =>
        {
            try
            {
                var actor = RequestActor.KnownName(http);
                var result = await events.ReceiveInboundAsync(request, actor, ct);
                return Results.Created($"/api/events/{result.Event.Id}", result);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("ReceiveInboundEvent");

        app.MapGet("/api/events/subscriptions", async (IntegrationEventService events) =>
        {
            return Results.Ok(await events.ListSubscriptionsAsync());
        }).WithName("ListEventSubscriptions");

        app.MapGet("/api/events/subscriptions/{id}", async (string id, IntegrationEventService events) =>
        {
            var sub = await events.GetSubscriptionAsync(id);
            return sub is null ? Results.NotFound() : Results.Ok(sub);
        }).WithName("GetEventSubscription");

        app.MapPost("/api/events/subscriptions", async (
            EventSubscriptionRequest request,
            IntegrationEventService events,
            CancellationToken ct) =>
        {
            try
            {
                var created = await events.CreateSubscriptionAsync(request, ct);
                return Results.Created($"/api/events/subscriptions/{created.Id}", created);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("CreateEventSubscription");

        app.MapPut("/api/events/subscriptions/{id}", async (
            string id,
            EventSubscriptionRequest request,
            IntegrationEventService events,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await events.UpdateSubscriptionAsync(id, request, ct);
                return updated is null ? Results.NotFound() : Results.Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("UpdateEventSubscription");

        app.MapDelete("/api/events/subscriptions/{id}", async (string id, IntegrationEventService events) =>
        {
            var deleted = await events.DeleteSubscriptionAsync(id);
            return deleted ? Results.NoContent() : Results.NotFound();
        }).WithName("DeleteEventSubscription");

        app.MapGet("/api/events/deliveries", async (
            IntegrationEventService events,
            string? subscriptionId,
            string? eventId,
            string? status,
            int? limit) =>
        {
            return Results.Ok(await events.ListDeliveriesAsync(subscriptionId, eventId, status, limit ?? 100));
        }).WithName("ListEventDeliveries");

        app.MapPost("/api/events/deliveries/retry", async (
            RetryDeliveriesRequest? request,
            IntegrationEventService events,
            CancellationToken ct) =>
        {
            var result = await events.RetryDeliveriesAsync(request, ct);
            return Results.Ok(result);
        }).WithName("RetryEventDeliveries");
    }
}
