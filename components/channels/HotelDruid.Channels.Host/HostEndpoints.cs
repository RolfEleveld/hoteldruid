using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public static class HostEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok(new { ok = true }));

        app.MapPost("/api/host/admin/tokens", async (HttpContext context, HostTokenWrite body, HostTokenService tokens, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (created, error) = await tokens.CreateAsync(body);
            return error is null ? Results.Ok(created) : Results.BadRequest(new { error });
        });

        app.MapGet("/api/host/admin/tokens", async (HttpContext context, HostTokenService tokens, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            return Results.Ok(await tokens.ListAsync());
        });

        app.MapPost("/api/host/admin/tokens/{id}/revoke", async (HttpContext context, string id, HostTokenService tokens, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (record, error) = await tokens.RevokeAsync(id);
            return error is null ? Results.Ok(record) : Results.NotFound(new { error });
        });

        app.MapPost("/api/host/admin/tokens/{id}/replace", async (HttpContext context, string id, HostTokenService tokens, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (created, error) = await tokens.ReplaceAsync(id);
            return error is null ? Results.Ok(created) : Results.NotFound(new { error });
        });

        app.MapPut("/api/host/admin/google/{hotelId}", async (HttpContext context, string hotelId, HostGoogleAriTarget body, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (view, error) = await google.SaveAsync(hotelId, body);
            return error is null ? Results.Ok(view) : Results.BadRequest(new { error });
        });

        app.MapGet("/api/host/admin/google/{hotelId}", async (HttpContext context, string hotelId, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var view = await google.ReadAsync(hotelId);
            return view is null ? Results.NotFound(new { error = "google-target-missing" }) : Results.Ok(view);
        });

        app.MapDelete("/api/host/admin/google/{hotelId}", async (HttpContext context, string hotelId, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            return await google.DeleteAsync(hotelId) ? Results.NoContent() : Results.NotFound(new { error = "google-target-missing" });
        });

        app.MapPost("/api/host/admin/google/{hotelId}/push", async (HttpContext context, string hotelId, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (result, status, error) = await google.PushAsync(hotelId, force: true);
            await context.RequestServices.GetRequiredService<HostRuntime>().PublishGoogleStateAsync(hotelId);
            if (status == 404)
                return Results.NotFound(new { error });
            if (status == 409)
                return Results.Json(new { error, result }, statusCode: 409);
            if (status >= 400)
                return Results.Json(new { error, result }, statusCode: status);
            return Results.Ok(result);
        });

        app.MapGet("/api/host/admin/google/{hotelId}/listings", async (HttpContext context, string hotelId, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (xml, error) = await google.HotelListAsync(hotelId);
            if (error is "google-target-missing")
                return Results.NotFound(new { error });
            return error is null
                ? Results.Content(xml!, "application/xml; charset=utf-8")
                : Results.Json(new { error }, statusCode: 409);
        });

        app.MapGet("/api/host/admin/google/{hotelId}/preview", async (HttpContext context, string hotelId, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (preview, error) = await google.PreviewAsync(hotelId);
            if (error is "google-target-missing")
                return Results.NotFound(new { error });
            return error is null ? Results.Ok(preview) : Results.Json(new { error }, statusCode: 409);
        });

        app.MapGet("/api/host/google/landing-pages/{hotelId}", async (HttpContext context, string hotelId, HostGoogleAri google, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (xml, error) = await google.LandingPagesAsync(hotelId);
            return error is null
                ? Results.Content(xml!, "application/xml; charset=utf-8")
                : Results.NotFound(new { error });
        });

        app.MapPut("/api/host/admin/booking/{hotelId}", async (HttpContext context, string hotelId, HostBookingTarget body, HostBookingCom booking, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (view, error) = await booking.SaveAsync(hotelId, body);
            return error is null ? Results.Ok(view) : Results.BadRequest(new { error });
        });

        app.MapGet("/api/host/admin/booking/{hotelId}", async (HttpContext context, string hotelId, HostBookingCom booking, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var view = await booking.ReadAsync(hotelId);
            return view is null ? Results.NotFound(new { error = "booking-target-missing" }) : Results.Ok(view);
        });

        app.MapDelete("/api/host/admin/booking/{hotelId}", async (HttpContext context, string hotelId, HostBookingCom booking, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            return await booking.DeleteAsync(hotelId) ? Results.NoContent() : Results.NotFound(new { error = "booking-target-missing" });
        });

        app.MapPost("/api/host/admin/booking/{hotelId}/push", async (HttpContext context, string hotelId, HostBookingCom booking, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (result, status, error) = await booking.PushAsync(hotelId, force: true);
            await context.RequestServices.GetRequiredService<HostRuntime>().PublishBookingStateAsync(hotelId);
            if (status == 404)
                return Results.NotFound(new { error });
            if (status == 409)
                return Results.Json(new { error, result }, statusCode: 409);
            if (status >= 400)
                return Results.Json(new { error, result }, statusCode: status);
            return Results.Ok(result);
        });

        app.MapPost("/api/host/admin/booking/{hotelId}/poll", async (HttpContext context, string hotelId, HostRuntime runtime, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (result, status, error) = await runtime.PollBookingAsync(hotelId);
            if (status == 404)
                return Results.NotFound(new { error });
            if (status == 409)
                return Results.Json(new { error, result }, statusCode: 409);
            if (status >= 400)
                return Results.Json(new { error, result }, statusCode: status);
            return Results.Ok(result);
        });

        app.MapPost("/api/host/admin/booking/{hotelId}/report", async (HttpContext context, string hotelId, ChannelHostBookingReport body, HostBookingCom booking, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (result, status, error) = await booking.ReportAsync(hotelId, body);
            await context.RequestServices.GetRequiredService<HostRuntime>().PublishBookingStateAsync(hotelId);
            if (status == 404)
                return Results.NotFound(new { error });
            if (status >= 400)
                return Results.Json(new { error, result }, statusCode: status);
            return Results.Ok(result);
        });

        app.MapGet("/api/host/admin/booking/{hotelId}/preview", async (HttpContext context, string hotelId, HostBookingCom booking, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (preview, error) = await booking.PreviewAsync(hotelId);
            if (error is "booking-target-missing")
                return Results.NotFound(new { error });
            return error is null ? Results.Ok(preview) : Results.Json(new { error }, statusCode: 409);
        });

        MapConnector(app, "expedia");
        MapConnector(app, "airbnb");
        MapWebsite(app);
        MapSample<HostCustomApi>(app, "custom");

        app.MapPut("/api/host/admin/hotels/{hotelId}/public-key", async (HttpContext context, string hotelId, HostPublicKeyWrite body, HostRuntime runtime, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (hotel, error) = await runtime.SavePublicKeyAsync(hotelId, body.PublicKeyPem);
            return error is null ? Results.Ok(new { hotel!.Id, hotel.PublicKeyAt }) : Results.BadRequest(new { error });
        });

        app.MapPut("/api/host/hotel/public-key", async (HttpContext context, HostPublicKeyWrite body, HostTokenService tokens, HostRuntime runtime) =>
        {
            var token = await HotelTokenAsync(context, tokens);
            if (token is null)
                return Results.Unauthorized();
            var (hotel, error) = await runtime.SavePublicKeyAsync(token.HotelId, body.PublicKeyPem);
            return error is null ? Results.Ok(new { hotel!.Id, hotel.PublicKeyAt }) : Results.BadRequest(new { error });
        });

        app.MapPost("/api/host/hotel/availability", async (HttpContext context, ChannelHostAvailabilityPublish body, HostTokenService tokens, HostRuntime runtime) =>
        {
            var token = await HotelTokenAsync(context, tokens);
            if (token is null)
                return Results.Unauthorized();
            var (cache, changed, error) = await runtime.PublishAvailabilityAsync(body);
            return error is null ? Results.Ok(new { cache!.ChannelId, cache.Hash, cache.Version, changed }) : Results.BadRequest(new { error });
        });

        app.MapPost("/api/host/hotel/rates", async (HttpContext context, ChannelHostRatesPublish body, HostTokenService tokens, HostRuntime runtime) =>
        {
            var token = await HotelTokenAsync(context, tokens);
            if (token is null)
                return Results.Unauthorized();
            var (cache, changed, error) = await runtime.PublishRatesAsync(body);
            return error is null ? Results.Ok(new { cache!.ChannelId, cache.Hash, cache.Version, changed }) : Results.BadRequest(new { error });
        });

        app.MapPost("/api/host/hotel/requests/{id}/result", async (HttpContext context, string id, ChannelHostActionResult body, HostTokenService tokens, HostRuntime runtime) =>
        {
            var token = await HotelTokenAsync(context, tokens);
            if (token is null)
                return Results.Unauthorized();
            body.RequestId = string.IsNullOrWhiteSpace(body.RequestId) ? id : body.RequestId;
            await runtime.ApplyActionAsync(body);
            var delivery = await runtime.Store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, body.RequestId);
            return Results.Ok(delivery);
        });

        app.MapGet("/api/host/availability", async (HttpContext context, string? channelId, HostTokenService tokens, HostRuntime runtime) =>
            await ReadCachedAsync(context, channelId, tokens, runtime, rates: false));

        app.MapGet("/api/host/rates", async (HttpContext context, string? channelId, HostTokenService tokens, HostRuntime runtime) =>
            await ReadCachedAsync(context, channelId, tokens, runtime, rates: true));

        app.MapGet("/api/host/channels/{channelId}/availability", async (HttpContext context, string channelId, HostTokenService tokens, HostRuntime runtime) =>
            await ReadCachedAsync(context, channelId, tokens, runtime, rates: false));

        app.MapGet("/api/host/channels/{channelId}/rates", async (HttpContext context, string channelId, HostTokenService tokens, HostRuntime runtime) =>
            await ReadCachedAsync(context, channelId, tokens, runtime, rates: true));

        app.MapPost("/api/host/requests", SubmitAsync);
        app.MapPost("/api/host/channels/{channelId}/requests", async (
            HttpContext context,
            string channelId,
            ChannelHostRequestPayload body,
            HostTokenService tokens,
            HostRuntime runtime) =>
        {
            body.ChannelId = channelId;
            return await SubmitCoreAsync(context, body, tokens, runtime);
        });

        app.MapGet("/api/host/requests/{id}", async (HttpContext context, string id, HostTokenService tokens, HostRuntime runtime) =>
        {
            var token = await CallerAsync(context, tokens);
            if (token is null)
                return Results.Unauthorized();
            if (token.Role == ChannelHostRoles.WebForm)
                return Forbidden();
            var delivery = await runtime.Store.GetAsync<HostDeliveryRecord>(HostCollections.Deliveries, id);
            if (delivery is null)
                return Results.NotFound(new { error = "request-missing" });
            if (!string.IsNullOrWhiteSpace(token.ChannelId)
                && !string.Equals(token.ChannelId, delivery.ChannelId, StringComparison.OrdinalIgnoreCase))
                return Forbidden();
            return Results.Ok(delivery);
        });

        app.MapGet("/widget", WidgetPage);
        app.MapGet("/book", WidgetPage);
        app.MapGet("/widget/embed.js", () => Results.Text(HostWidget.EmbedScript(), "application/javascript; charset=utf-8"));

        app.MapGet("/api/widget/quotes", QuoteAsync);
        app.MapGet("/api/host/widget/quotes", QuoteAsync);
        app.MapPost("/api/widget/requests", WidgetSubmitAsync);
        app.MapPost("/api/host/widget/requests", WidgetSubmitAsync);

        app.Map("/ws/hotel", async (HttpContext context, HostTokenService tokens, HostRuntime runtime) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var token = await HotelTokenAsync(context, tokens);
            if (token is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            await runtime.AttachHotelAsync(token.HotelId, socket, context.RequestAborted);
        });
    }

    private static async Task<IResult> SubmitAsync(
        HttpContext context,
        ChannelHostRequestPayload body,
        HostTokenService tokens,
        HostRuntime runtime)
        => await SubmitCoreAsync(context, body, tokens, runtime);

    private static async Task<IResult> SubmitCoreAsync(
        HttpContext context,
        ChannelHostRequestPayload body,
        HostTokenService tokens,
        HostRuntime runtime)
    {
        var token = await CallerAsync(context, tokens);
        if (token is null)
            return Results.Unauthorized();
        if (token.Role == ChannelHostRoles.Hotel)
            return Forbidden();
        if (token.Role == ChannelHostRoles.WebForm)
        {
            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            if (!runtime.AllowWebForm(token.Id, ip))
                return Results.Json(new { error = "rate-limited" }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        var (delivery, result, status, error) = await runtime.SubmitAsync(token, body);
        if (status == 503)
            return Results.Json(new { error = error ?? ChannelHostStatus.HotelOffline, message = "hotel not reachable / not bookable now" }, statusCode: 503);
        if (status == 409)
            return Results.Json(new { error }, statusCode: 409);
        if (status == 403)
            return Forbidden();
        if (status == 400)
            return Results.BadRequest(new { error });
        if (status == 202)
            return Results.Json(new { delivery, status = delivery?.Status, error }, statusCode: 202);
        return Results.Ok(new { delivery, result });
    }

    private static async Task<IResult> ReadCachedAsync(
        HttpContext context,
        string? channelId,
        HostTokenService tokens,
        HostRuntime runtime,
        bool rates)
    {
        var token = await CallerAsync(context, tokens);
        if (token is null)
            return Results.Unauthorized();
        var channel = string.IsNullOrWhiteSpace(channelId) ? token.ChannelId : channelId.Trim();
        if (string.IsNullOrWhiteSpace(channel))
            return Results.BadRequest(new { error = "channel-required" });
        if (!string.IsNullOrWhiteSpace(token.ChannelId)
            && !string.Equals(token.ChannelId, channel, StringComparison.OrdinalIgnoreCase)
            && token.Role != ChannelHostRoles.Hotel)
            return Forbidden();

        if (rates)
        {
            var cache = await runtime.ReadRatesAsync(channel);
            return cache is null ? Results.NotFound(new { error = "rates-missing" }) : Results.Ok(cache);
        }

        var availability = await runtime.ReadAvailabilityAsync(channel);
        return availability is null ? Results.NotFound(new { error = "availability-missing" }) : Results.Ok(availability);
    }

    private static async Task<HostTokenRecord?> HotelTokenAsync(HttpContext context, HostTokenService tokens)
    {
        var token = await tokens.ResolveAsync(ReadSecret(context));
        return token is not null && token.Role == ChannelHostRoles.Hotel ? token : null;
    }

    private static async Task<HostTokenRecord?> CallerAsync(HttpContext context, HostTokenService tokens)
        => await tokens.ResolveAsync(ReadSecret(context));

    public static string? ReadSecret(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return header["Bearer ".Length..].Trim();
        if (header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..].Trim()));
                var colon = raw.IndexOf(':');
                return colon >= 0 ? raw[(colon + 1)..] : raw;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        var query = context.Request.Query["access_token"].ToString();
        if (string.IsNullOrWhiteSpace(query))
            query = context.Request.Query["token"].ToString();
        return string.IsNullOrWhiteSpace(query) ? null : query;
    }

    private static IResult WidgetPage(HttpContext context)
        => Results.Content(HostWidget.Page(HostWidget.Read(context.Request)), "text/html; charset=utf-8");

    private static async Task<IResult> QuoteAsync(HttpContext context, HostTokenService tokens, HostRuntime runtime)
    {
        var token = await WidgetTokenAsync(context, tokens, runtime);
        if (token.Error is not null)
            return token.Error;
        var query = new HostQuoteQuery
        {
            Arrival = FirstQuery(context, "arrival", "checkin"),
            Departure = FirstQuery(context, "departure", "checkout"),
            Guests = int.TryParse(FirstQuery(context, "guests", "adults"), out var guests) ? guests : 1,
            RoomTypeId = FirstQuery(context, "roomTypeId", "roomType"),
            OfferId = FirstQuery(context, "offerId", "offer"),
            TariffId = FirstQuery(context, "tariffId", "rate"),
            Lang = HostWidget.NormalizeLang(FirstQuery(context, "lang"))
        };
        var (result, error) = await runtime.QuoteAsync(token.Record!, query);
        if (error is "dates-required" or "dates-invalid")
            return Results.BadRequest(new { error });
        if (error is not null)
            return Results.Json(new { error, available = false }, statusCode: StatusCodes.Status409Conflict);
        return Results.Ok(result);
    }

    private static async Task<IResult> WidgetSubmitAsync(
        HttpContext context,
        ChannelHostRequestPayload body,
        HostTokenService tokens,
        HostRuntime runtime)
    {
        var token = await WidgetTokenAsync(context, tokens, runtime);
        if (token.Error is not null)
            return token.Error;

        var (quote, quoteError) = await runtime.QuoteAsync(token.Record!, new HostQuoteQuery
        {
            Arrival = body.Arrival,
            Departure = body.Departure,
            Guests = body.Guests,
            RoomTypeId = body.RoomTypeId,
            OfferId = body.OfferId
        });
        if (quoteError is "dates-required" or "dates-invalid")
            return Results.BadRequest(new { error = quoteError });
        if (quoteError is not null)
            return Results.Json(new { error = quoteError, available = false }, statusCode: StatusCodes.Status409Conflict);

        var chosen = HostQuote.Find(quote!, body.OfferId, body.RoomTypeId, null);
        if (chosen is null)
            return Results.Json(new { error = "unavailable", available = false }, statusCode: StatusCodes.Status409Conflict);

        body.ChannelId = token.Record!.ChannelId ?? body.ChannelId;
        body.OfferId = chosen.OfferId;
        body.RoomTypeId = chosen.RoomTypeId;
        if (string.IsNullOrWhiteSpace(body.RequestType))
            body.RequestType = quote!.RequestType;
        if (string.IsNullOrWhiteSpace(body.LastName))
            return Results.BadRequest(new { error = "guest-required" });

        var (delivery, result, status, error) = await runtime.SubmitAsync(token.Record, body);
        if (status == 503)
            return Results.Json(new { error = error ?? ChannelHostStatus.HotelOffline, message = "hotel not reachable / not bookable now" }, statusCode: 503);
        if (status == 409)
            return Results.Json(new { error }, statusCode: 409);
        if (status == 403)
            return Forbidden();
        if (status == 400)
            return Results.BadRequest(new { error });

        var payload = new
        {
            status = delivery?.Status,
            confirmationCode = result?.ConfirmationCode ?? delivery?.ConfirmationCode,
            requestId = delivery?.RequestId,
            bookingReference = delivery?.BookingReference,
            delivery,
            result,
            error
        };
        return status == 202 ? Results.Json(payload, statusCode: 202) : Results.Ok(payload);
    }

    private static async Task<(HostTokenRecord? Record, IResult? Error)> WidgetTokenAsync(
        HttpContext context,
        HostTokenService tokens,
        HostRuntime runtime)
    {
        var token = await CallerAsync(context, tokens);
        if (token is null)
            return (null, Results.Unauthorized());
        if (token.Role != ChannelHostRoles.WebForm)
            return (null, Forbidden());
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!runtime.AllowWebForm(token.Id, ip))
            return (null, Results.Json(new { error = "rate-limited" }, statusCode: StatusCodes.Status429TooManyRequests));
        return (token, null);
    }

    private static string FirstQuery(HttpContext context, params string[] names)
    {
        foreach (var name in names)
        {
            var value = context.Request.Query[name].ToString();
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }

    private static void MapConnector(WebApplication app, string name)
    {
        if (string.Equals(name, "expedia", StringComparison.OrdinalIgnoreCase))
        {
            app.MapPut("/api/host/admin/expedia/{hotelId}", async (HttpContext context, string hotelId, HostExpediaTarget body, HostExpedia expedia, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                var (view, error) = await expedia.SaveAsync(hotelId, body);
                return error is null ? Results.Ok(view) : Results.BadRequest(new { error });
            });
            app.MapGet("/api/host/admin/expedia/{hotelId}", async (HttpContext context, string hotelId, HostExpedia expedia, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                var view = await expedia.ReadAsync(hotelId);
                return view is null ? Results.NotFound(new { error = "expedia-target-missing" }) : Results.Ok(view);
            });
            app.MapDelete("/api/host/admin/expedia/{hotelId}", async (HttpContext context, string hotelId, HostExpedia expedia, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                return await expedia.DeleteAsync(hotelId) ? Results.NoContent() : Results.NotFound(new { error = "expedia-target-missing" });
            });
            app.MapPost("/api/host/admin/expedia/{hotelId}/push", async (HttpContext context, string hotelId, HostExpedia expedia, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                var (result, status, error) = await expedia.PushAsync(hotelId, force: true);
                await context.RequestServices.GetRequiredService<HostRuntime>().PublishExpediaStateAsync(hotelId);
                if (status == 404)
                    return Results.NotFound(new { error });
                if (status >= 400)
                    return Results.Json(new { error, result }, statusCode: status);
                return Results.Ok(result);
            });
            app.MapPost("/api/host/admin/expedia/{hotelId}/poll", async (HttpContext context, string hotelId, HostRuntime runtime, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                var (result, status, error) = await runtime.PollExpediaAsync(hotelId);
                if (status == 404)
                    return Results.NotFound(new { error });
                if (status >= 400)
                    return Results.Json(new { error, result }, statusCode: status);
                return Results.Ok(result);
            });
            app.MapGet("/api/host/admin/expedia/{hotelId}/preview", async (HttpContext context, string hotelId, HostExpedia expedia, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                var (preview, error) = await expedia.PreviewAsync(hotelId);
                if (error is "expedia-target-missing")
                    return Results.NotFound(new { error });
                return error is null ? Results.Ok(preview) : Results.Json(new { error }, statusCode: 409);
            });
            app.MapPost("/api/host/admin/expedia/{hotelId}/reservations", async (HttpContext context, string hotelId, HostExpediaReservation body, HostExpedia expedia, HostRuntime runtime, HostOptions options) =>
            {
                if (!IsAdmin(context, options))
                    return AdminDenied(options);
                var view = await expedia.ReadAsync(hotelId);
                if (view is null)
                    return Results.NotFound(new { error = "expedia-target-missing" });
                var handoff = await runtime.SubmitIncomingAsync(hotelId, expedia.ToIncoming(view.Target, body));
                return Results.Json(handoff, statusCode: handoff.Status == 0 ? 200 : handoff.Status);
            });
            return;
        }

        app.MapPut("/api/host/admin/airbnb/{hotelId}", async (HttpContext context, string hotelId, HostAirbnbTarget body, HostAirbnb airbnb, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (view, error) = await airbnb.SaveAsync(hotelId, body);
            return error is null ? Results.Ok(view) : Results.BadRequest(new { error });
        });
        app.MapGet("/api/host/admin/airbnb/{hotelId}", async (HttpContext context, string hotelId, HostAirbnb airbnb, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var view = await airbnb.ReadAsync(hotelId);
            return view is null ? Results.NotFound(new { error = "airbnb-target-missing" }) : Results.Ok(view);
        });
        app.MapDelete("/api/host/admin/airbnb/{hotelId}", async (HttpContext context, string hotelId, HostAirbnb airbnb, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            return await airbnb.DeleteAsync(hotelId) ? Results.NoContent() : Results.NotFound(new { error = "airbnb-target-missing" });
        });
        app.MapPost("/api/host/admin/airbnb/{hotelId}/push", async (HttpContext context, string hotelId, HostAirbnb airbnb, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (result, status, error) = await airbnb.PushAsync(hotelId, force: true);
            await context.RequestServices.GetRequiredService<HostRuntime>().PublishAirbnbStateAsync(hotelId);
            if (status == 404)
                return Results.NotFound(new { error });
            if (status >= 400)
                return Results.Json(new { error, result }, statusCode: status);
            return Results.Ok(result);
        });
        app.MapPost("/api/host/admin/airbnb/{hotelId}/poll", async (HttpContext context, string hotelId, HostRuntime runtime, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (result, status, error) = await runtime.PollAirbnbAsync(hotelId);
            if (status == 404)
                return Results.NotFound(new { error });
            if (status >= 400)
                return Results.Json(new { error, result }, statusCode: status);
            return Results.Ok(result);
        });
        app.MapGet("/api/host/admin/airbnb/{hotelId}/preview", async (HttpContext context, string hotelId, HostAirbnb airbnb, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (preview, error) = await airbnb.PreviewAsync(hotelId);
            if (error is "airbnb-target-missing")
                return Results.NotFound(new { error });
            return error is null ? Results.Ok(preview) : Results.Json(new { error }, statusCode: 409);
        });
        app.MapPost("/api/host/admin/airbnb/{hotelId}/reservations", async (HttpContext context, string hotelId, HostAirbnbReservation body, HostAirbnb airbnb, HostRuntime runtime, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var view = await airbnb.ReadAsync(hotelId);
            if (view is null)
                return Results.NotFound(new { error = "airbnb-target-missing" });
            var handoff = await runtime.SubmitIncomingAsync(hotelId, airbnb.ToIncoming(view.Target, body));
            return Results.Json(handoff, statusCode: handoff.Status == 0 ? 200 : handoff.Status);
        });
    }

    private static void MapWebsite(WebApplication app)
    {
        app.MapPut("/api/host/admin/website/{hotelId}", async (HttpContext context, string hotelId, HostWebsiteTarget body, HostWebsite website, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (view, error) = await website.SaveAsync(hotelId, body);
            return error is null ? Results.Ok(view) : Results.BadRequest(new { error });
        });
        app.MapGet("/api/host/admin/website/{hotelId}", async (HttpContext context, string hotelId, HostWebsite website, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var view = await website.ReadAsync(hotelId);
            return view is null ? Results.NotFound(new { error = "website-target-missing" }) : Results.Ok(view);
        });
        app.MapDelete("/api/host/admin/website/{hotelId}", async (HttpContext context, string hotelId, HostWebsite website, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            return await website.DeleteAsync(hotelId) ? Results.NoContent() : Results.NotFound(new { error = "website-target-missing" });
        });
    }

    private static void MapSample<TConnector>(WebApplication app, string name)
        where TConnector : class, IHostSampleConnector
    {
        app.MapPut($"/api/host/admin/{name}/{{hotelId}}", async (HttpContext context, string hotelId, HostSampleOtaTarget body, TConnector connector, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var (view, error) = await connector.SaveAsync(hotelId, body);
            return error is null ? Results.Ok(view) : Results.BadRequest(new { error });
        });

        app.MapGet($"/api/host/admin/{name}/{{hotelId}}", async (HttpContext context, string hotelId, TConnector connector, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            var view = await connector.ReadAsync(hotelId);
            return view is null ? Results.NotFound(new { error = name + "-target-missing" }) : Results.Ok(view);
        });

        app.MapDelete($"/api/host/admin/{name}/{{hotelId}}", async (HttpContext context, string hotelId, TConnector connector, HostOptions options) =>
        {
            if (!IsAdmin(context, options))
                return AdminDenied(options);
            return await connector.DeleteAsync(hotelId) ? Results.NoContent() : Results.NotFound(new { error = name + "-target-missing" });
        });
    }

    private static bool IsAdmin(HttpContext context, HostOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AdminToken))
            return false;
        var secret = ReadSecret(context);
        if (string.IsNullOrWhiteSpace(secret))
            secret = context.Request.Headers["X-HotelDruid-Host-Admin"].ToString();
        return string.Equals(secret, options.AdminToken, StringComparison.Ordinal);
    }

    private static IResult Forbidden()
        => Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult AdminDenied(HostOptions options)
        => string.IsNullOrWhiteSpace(options.AdminToken)
            ? Results.Json(new { error = "admin-token-missing" }, statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.Unauthorized();
}
