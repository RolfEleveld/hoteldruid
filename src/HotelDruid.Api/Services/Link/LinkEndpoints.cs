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

        app.MapPut("/api/link/settings", async (LinkSettings request, LinkSettingsStore store) =>
        {
            try
            {
                return Results.Ok(await store.WriteAsync(request));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/link/status", async (LinkHub hub) => Results.Ok(await hub.StatusAsync()));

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

        app.MapGet("/api/link/feed", async (HttpContext context, long? after, string? houses, string? node, int? wait, LinkHub hub, LinkSettingsStore store, CancellationToken cancellationToken) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            await hub.TouchAsync(node);
            var houseList = (houses ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var page = await hub.ReadFeedAsync(after ?? 0, houseList, node);
            var hold = Math.Clamp(wait ?? 0, 0, 25);
            if (page.Entries.Count == 0 && hold > 0)
            {
                await hub.WaitForFeedAsync(after ?? 0, TimeSpan.FromSeconds(hold), cancellationToken);
                page = await hub.ReadFeedAsync(after ?? 0, houseList, node);
            }

            await WriteJsonAsync(context, page);
        });

        app.MapPost("/api/link/heartbeat", async (HttpContext context, LinkHub hub, LinkSettingsStore store) =>
        {
            var settings = await store.ReadAsync();
            if (!AllowPublisher(settings, context))
                return;
            var hello = await ReadJsonAsync<LinkPeer>(context) ?? new LinkPeer();
            await hub.TouchAsync(hello.NodeId);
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
