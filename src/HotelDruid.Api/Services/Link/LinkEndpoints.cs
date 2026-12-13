using System.IO.Compression;
using System.Text;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services.Link;

public static class LinkEndpoints
{
    private const int MaxBytes = 8 * 1024 * 1024;

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/link/settings", async (LinkSettingsStore store) => Results.Ok(await store.ReadAsync()));

        app.MapPut("/api/link/settings", async (LinkSettings request, LinkSettingsStore store, LinkHub hub) =>
        {
            try
            {
                var previous = await store.ReadAsync();
                var saved = await store.WriteAsync(request);
                if (saved.SendHistory && !previous.SendHistory)
                    await hub.ResetHistoryAsync();
                if (saved.Standby && !previous.Standby)
                    await hub.RewindStandbyAsync();
                await hub.NoteViewChangeAsync(previous, saved);
                return Results.Ok(saved);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/link/status", async (LinkHub hub) => Results.Ok(await hub.StatusAsync()));

        app.MapPost("/api/link/promote", async (LinkHub hub) =>
        {
            try
            {
                await hub.PromoteAsync();
                return Results.Ok(await hub.StatusAsync());
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/link/sync", async (LinkHub hub, CancellationToken cancellationToken) =>
        {
            try
            {
                await hub.SyncAsync(cancellationToken);
                return Results.Ok(await hub.StatusAsync());
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/api/link/push", async (HttpContext context, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            var batch = await ReadJsonAsync<List<LinkEnvelope>>(context) ?? new List<LinkEnvelope>();
            if (batch.Count > 0)
                await hub.TouchAsync(batch[0].Origin);
            await WriteJsonAsync(context, await hub.AcceptPushAsync(batch));
        });

        app.MapGet("/api/link/feed", async (HttpContext context, long? after, string? houses, string? node, string? view, int? wait, LinkHub hub, LinkSettingsStore store, CancellationToken cancellationToken) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            await hub.TouchAsync(node, after);
            var houseList = HouseList(houses);
            var page = await hub.ReadFeedAsync(after ?? 0, houseList, node, view);
            var hold = Math.Clamp(wait ?? 0, 0, 25);
            if (page.Entries.Count == 0 && hold > 0)
            {
                await hub.WaitForFeedAsync(after ?? 0, TimeSpan.FromSeconds(hold), cancellationToken);
                page = await hub.ReadFeedAsync(after ?? 0, houseList, node, view);
            }

            await WriteJsonAsync(context, page);
        });

        app.MapGet("/api/link/snapshot", async (HttpContext context, string? houses, string? view, string? part, int? skip, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            await WriteJsonAsync(context, await hub.SnapshotAsync(HouseList(houses), view, part, skip ?? 0));
        });

        app.MapGet("/api/link/keep", async (HttpContext context, string? houses, string? view, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            await WriteJsonAsync(context, await hub.KeepAsync(HouseList(houses), view));
        });

        app.MapGet("/api/link/query/bookings", async (HttpContext context, int? year, DateOnly? from, DateOnly? to, string? clientId, string? groupCode, string? houses, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            await WriteJsonAsync(context, await hub.QueryBookingsAsync(HouseList(houses), year, from, to, clientId, groupCode));
        });

        app.MapGet("/api/link/query/bookings/{id}", async (HttpContext context, string id, string? houses, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            var booking = await hub.QueryBookingAsync(HouseList(houses), id);
            if (booking is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await WriteJsonAsync(context, booking);
        });

        app.MapGet("/api/link/query/clients/{id}", async (HttpContext context, string id, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            var guest = await hub.QueryClientAsync(id);
            if (guest is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await WriteJsonAsync(context, guest);
        });

        app.MapGet("/api/link/query/clients", async (HttpContext context, DateOnly? from, DateOnly? to, string? lastName, string? houses, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            await WriteJsonAsync(context, await hub.QueryClientsAsync(HouseList(houses), from, to, lastName));
        });

        app.MapPost("/api/link/heartbeat", async (HttpContext context, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            var hello = await ReadJsonAsync<LinkPeer>(context) ?? new LinkPeer();
            await hub.TouchAsync(hello.NodeId, hello.Sequence);
            await WriteJsonAsync(context, new LinkPeer { NodeId = hello.NodeId, LastSeen = DateTimeOffset.UtcNow, Alive = true });
        });

        app.MapPost("/api/link/log", async (HttpContext context, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!settings.Enabled || settings.Role is not ("publisher" or "subscriber"))
                return Results.NotFound();
            if (!LinkHub.TokenMatches(settings.Token, context.Request.Headers["X-HotelDruid-Link"]))
                return Results.Unauthorized();
            var line = await ReadJsonAsync<LinkLogLine>(context) ?? new LinkLogLine();
            await hub.NoteLogAsync(line.Source, line.Text);
            return Results.Accepted();
        });
    }

    private static string[] HouseList(string? houses) =>
        (houses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool AllowPublisher(LinkSettings settings, HttpContext context)
    {
        if (!settings.Enabled || settings.Role != "publisher")
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return false;
        }

        if (!LinkHub.TokenMatches(settings.Token, context.Request.Headers["X-HotelDruid-Link"]))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return false;
        }

        return true;
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context)
    {
        Stream stream = context.Request.Body;
        if (context.Request.Headers.ContentEncoding.Any(value => value?.Contains("gzip", StringComparison.OrdinalIgnoreCase) == true))
            stream = new GZipStream(stream, CompressionMode.Decompress);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            if (memory.Length + read > MaxBytes)
                throw new InvalidOperationException("The link batch is larger than 8 MB.");
            memory.Write(buffer, 0, read);
        }

        if (memory.Length == 0)
            return default;
        return JsonSerializer.Deserialize<T>(memory.ToArray(), LinkSettingsStore.Json);
    }

    private static async Task WriteJsonAsync(HttpContext context, object value)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, LinkSettingsStore.Json);
        context.Response.ContentType = "application/json";
        var gzip = context.Request.Headers.AcceptEncoding.Any(encoding => encoding?.Contains("gzip", StringComparison.OrdinalIgnoreCase) == true);
        if (!gzip)
        {
            context.Response.ContentLength = json.Length;
            await context.Response.Body.WriteAsync(json);
            return;
        }

        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            await zip.WriteAsync(json);
            await zip.FlushAsync();
        }

        var payload = buffer.ToArray();
        context.Response.Headers.ContentEncoding = "gzip";
        context.Response.ContentLength = payload.Length;
        await context.Response.Body.WriteAsync(payload);
    }
}
