using HotelDruid.Extensions.Tls;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services.SecurePath;

/// <summary>
/// When assure secure path and storage is on, public calls need HTTPS.
/// TLS 1.3 is required unless a trusted proxy already terminated TLS.
/// Loopback stays open for the local channel agent and the health check.
/// </summary>
public sealed class SecurePathMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ISystemConfigurationStore configuration)
    {
        var config = await configuration.GetAsync();
        if (config?.AssureSecurePathAndStorage != true || IsLoopback(context) || IsOpenPath(context.Request.Path))
        {
            await next(context);
            return;
        }

        var tls = TlsExtension.Inspect(context);
        if (!tls.Https)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "tls-required" });
            return;
        }

        if (!tls.Tls13)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "tls13-required" });
            return;
        }

        await next(context);
    }

    private static bool IsLoopback(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        return address is not null && System.Net.IPAddress.IsLoopback(address);
    }

    private static bool IsOpenPath(PathString path)
        => path.StartsWithSegments("/health") || path.StartsWithSegments("/api/status");
}
