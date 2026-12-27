using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HotelDruid.Channels;

public static class ChannelEndpoints
{
    public static void Map(
        IEndpointRouteBuilder app,
        Func<HttpContext, bool> isAdministrator,
        Func<HttpContext, bool> isLoopback,
        Func<HttpContext, bool> usedPat)
    {
        app.MapGet("/api/channels/components", async (ChannelComponentService components) =>
            Results.Ok(await components.CatalogAsync()));

        app.MapPost("/api/channels/components/{id}", async (HttpContext context, string id, ChannelComponentService components) =>
        {
            if (!isAdministrator(context))
                return Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);
            var (result, error) = await components.AddAsync(id);
            return error is null ? Results.Ok(result) : Results.BadRequest(new { error });
        });

        app.MapPost("/api/channels/recipes/{recipe}", async (HttpContext context, string recipe, ChannelComponentService components) =>
        {
            if (!isAdministrator(context))
                return Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);
            var (result, error) = await components.AddRecipeAsync(recipe);
            return error is null ? Results.Ok(result) : Results.BadRequest(new { error });
        });

        app.MapGet("/api/channels/status", async (ChannelService channels) =>
            Results.Ok(await channels.StatusAsync()));

        app.MapGet("/api/channels", async (ChannelService channels) =>
        {
            var status = await channels.StatusAsync();
            return status.Allowed ? Results.Ok(status.Channels) : Results.Conflict(new { error = "feature-off" });
        });

        app.MapPut("/api/channels/settings", async (HttpContext context, ChannelAgentSettings settings, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveSettingsAsync(settings);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapPost("/api/channels", async (HttpContext context, ChannelRecord channel, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var connector = ChannelHorizonStandards.NormalizeConnector(channel.Connector);
            if (channel.Enabled && ChannelHorizonStandards.IsKnown(connector))
            {
                var gate = context.RequestServices.GetService(typeof(ISecurePathSwitch)) as ISecurePathSwitch;
                if (gate is not null)
                {
                    var allowed = await gate.AllowsKnownConnectorAsync();
                    if (!allowed.Ok)
                        return Results.Conflict(new { error = allowed.Error });
                }
            }
            var (saved, error) = await channels.SaveChannelAsync(channel);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapPost("/api/channels/stand-in/requests", async (HttpContext context, StandInRequest request, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.QueueStandInAsync(request);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/deliveries", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListDeliveriesAsync());
        });

        app.MapGet("/api/channels/reservations", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListReservationsAsync());
        });

        app.MapPost("/api/channels/reservations", async (HttpContext context, ChannelIncomingReservation reservation, ChannelService channels) =>
        {
            if (!isAdministrator(context) && AgentGate(context, channels, isLoopback, usedPat) is not null)
                return Results.Forbid();
            var (saved, error) = await channels.AcceptReservationAsync(reservation);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/public-key", async (ChannelService channels) =>
        {
            var key = await channels.PublicKeyAsync();
            return key is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(key);
        });

        app.MapGet("/api/channels/booking-mapping", async (ChannelService channels) =>
        {
            var mapping = await channels.BookingMappingAsync();
            return mapping is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(mapping);
        });

        app.MapPut("/api/channels/booking-mapping", async (HttpContext context, ChannelBookingMapping mapping, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveBookingMappingAsync(mapping);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/booking-status", async (ChannelService channels) =>
        {
            var status = await channels.BookingStatusAsync();
            return status is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(status);
        });

        app.MapPost("/api/channels/booking-status", async (HttpContext context, ChannelBookingDeliveryState state, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            var (saved, error) = await channels.SaveBookingDeliveryStateAsync(state);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/google-mapping", async (ChannelService channels) =>
        {
            var mapping = await channels.GoogleMappingAsync();
            return mapping is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(mapping);
        });

        app.MapPut("/api/channels/google-mapping", async (HttpContext context, ChannelGoogleMapping mapping, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveGoogleMappingAsync(mapping);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/google-status", async (ChannelService channels) =>
        {
            var status = await channels.GoogleStatusAsync();
            return status is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(status);
        });

        app.MapPost("/api/channels/google-status", async (HttpContext context, ChannelGoogleDeliveryState state, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            var (saved, error) = await channels.SaveGoogleDeliveryStateAsync(state);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/expedia-mapping", async (ChannelService channels) =>
        {
            var mapping = await channels.ExpediaMappingAsync();
            return mapping is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(mapping);
        });

        app.MapPut("/api/channels/expedia-mapping", async (HttpContext context, ChannelExpediaMapping mapping, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveExpediaMappingAsync(mapping);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/expedia-status", async (ChannelService channels) =>
        {
            var status = await channels.ExpediaStatusAsync();
            return status is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(status);
        });

        app.MapPost("/api/channels/expedia-status", async (HttpContext context, ChannelExpediaDeliveryState state, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            var (saved, error) = await channels.SaveExpediaDeliveryStateAsync(state);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/airbnb-mapping", async (ChannelService channels) =>
        {
            var mapping = await channels.AirbnbMappingAsync();
            return mapping is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(mapping);
        });

        app.MapPut("/api/channels/airbnb-mapping", async (HttpContext context, ChannelAirbnbMapping mapping, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveAirbnbMappingAsync(mapping);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/airbnb-status", async (ChannelService channels) =>
        {
            var status = await channels.AirbnbStatusAsync();
            return status is null ? Results.Conflict(new { error = "feature-off" }) : Results.Ok(status);
        });

        app.MapPost("/api/channels/airbnb-status", async (HttpContext context, ChannelAirbnbDeliveryState state, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            var (saved, error) = await channels.SaveAirbnbDeliveryStateAsync(state);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapGet("/api/channels/booking-reports", async (HttpContext context, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            return Results.Ok(await channels.ListBookingReportsAsync());
        });

        app.MapPost("/api/channels/booking-reports/{id}/acked", async (
            HttpContext context,
            string id,
            ChannelHostBookingReportResult result,
            ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            var (saved, error) = await channels.CompleteBookingReportAsync(id, result);
            return error is null ? Results.Ok(saved) : Error(error ?? "report-missing");
        });

        app.MapGet("/api/channels/room-types", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListRoomTypesAsync());
        });

        app.MapPost("/api/channels/room-types", async (HttpContext context, ChannelRoomType roomType, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveRoomTypeAsync(roomType);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapDelete("/api/channels/room-types/{id}", async (HttpContext context, string id, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (ok, error) = await channels.DeleteRoomTypeAsync(id);
            return ok ? Results.NoContent() : Error(error ?? "room-type-missing");
        });

        app.MapGet("/api/channels/offers", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListOffersAsync());
        });

        app.MapPost("/api/channels/offers", async (HttpContext context, ChannelOffer offer, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveOfferAsync(offer);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapDelete("/api/channels/offers/{id}", async (HttpContext context, string id, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (ok, error) = await channels.DeleteOfferAsync(id);
            return ok ? Results.NoContent() : Error(error ?? "offer-missing");
        });

        app.MapGet("/api/channels/rate-plans", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListRatePlansPerRoomAsync());
        });

        app.MapGet("/api/channels/offer-rates", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListOfferRateSnapshotsAsync());
        });

        app.MapGet("/api/channels/sets", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListSetsAsync());
        });

        app.MapPost("/api/channels/sets", async (HttpContext context, ChannelSet set, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (saved, error) = await channels.SaveSetAsync(set);
            return error is null ? Results.Ok(saved) : Error(error);
        });

        app.MapDelete("/api/channels/sets/{id}", async (HttpContext context, string id, ChannelService channels) =>
        {
            if (!isAdministrator(context))
                return Results.Forbid();
            var (ok, error) = await channels.DeleteSetAsync(id);
            return ok ? Results.NoContent() : Error(error ?? "set-missing");
        });

        app.MapGet("/api/channels/availability", async (string? channelId, string? from, string? to, ChannelService channels) =>
        {
            var (result, error) = await channels.AvailabilityAsync(channelId, from, to);
            return error is null ? Results.Ok(result) : Error(error);
        });

        app.MapGet("/api/channels/availability/snapshots", async (ChannelService channels) =>
        {
            if (!await channels.FeatureAllowedAsync())
                return Results.Conflict(new { error = "feature-off" });
            return Results.Ok(await channels.ListAvailabilitySnapshotsAsync());
        });

        app.MapGet("/api/channels/agent/work", async (HttpContext context, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            return Results.Ok(await channels.WorkAsync());
        });

        app.MapPost("/api/channels/agent/tick", async (HttpContext context, ChannelService channels) =>
        {
            var gate = AgentGate(context, channels, isLoopback, usedPat);
            if (gate is not null)
                return gate;
            var settings = await channels.ReadSettingsAsync();
            var mode = usedPat(context) ? ChannelLimits.AuthPat : ChannelLimits.AuthServiceAccount;
            if (!string.Equals(settings.AuthMode, mode, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "auth-mismatch", expected = settings.AuthMode }, statusCode: StatusCodes.Status403Forbidden);
            var result = await channels.TickAsync(mode);
            return Results.Ok(result);
        });
    }

    private static IResult? AgentGate(
        HttpContext context,
        ChannelService channels,
        Func<HttpContext, bool> isLoopback,
        Func<HttpContext, bool> usedPat)
    {
        if (!isLoopback(context))
            return Results.Json(new { error = "loopback-required" }, statusCode: StatusCodes.Status403Forbidden);

        var header = context.Request.Headers[ChannelLimits.AgentHeader].ToString();
        if (!string.Equals(header, ChannelLimits.AgentHeaderValue, StringComparison.OrdinalIgnoreCase)
            && !usedPat(context))
            return Results.Json(new { error = "agent-required" }, statusCode: StatusCodes.Status403Forbidden);

        return null;
    }

    private static IResult Error(string error) => error switch
    {
        "feature-off" or "pat-off" or "auth-mismatch" => Results.Conflict(new { error }),
        "channel-missing" or "room-type-missing" or "offer-missing" or "room-missing" or "tariff-missing" or "set-missing"
            => Results.NotFound(new { error }),
        "room-type-in-use" or "offer-in-use" => Results.Conflict(new { error }),
        _ => Results.BadRequest(new { error })
    };
}
