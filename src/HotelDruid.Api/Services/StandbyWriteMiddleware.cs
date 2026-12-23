namespace HotelDruid.Api.Services;

/// <summary>
/// Standby rejects writes. Health, status, and the local activate call stay open.
/// </summary>
public sealed class StandbyWriteMiddleware
{
    private readonly RequestDelegate _next;

    public StandbyWriteMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, StandbyState standby)
    {
        if (!standby.IsStandby || IsSafe(context.Request.Method) || IsActivate(context.Request))
        {
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            error = "standby",
            message = "This house is staged and read-only until it is switched or activated."
        });
    }

    private static bool IsSafe(string method)
        => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    private static bool IsActivate(HttpRequest request)
        => HttpMethods.IsPost(request.Method)
            && request.Path.Equals("/api/system/activate", StringComparison.OrdinalIgnoreCase);
}
