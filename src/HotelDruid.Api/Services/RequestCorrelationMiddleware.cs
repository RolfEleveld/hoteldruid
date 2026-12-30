namespace HotelDruid.Api.Services;

/// <summary>
/// Assigns a correlation identifier to every HTTP request, echoes it on the
/// response, and opens a logging scope so downstream events can include it.
/// </summary>
public sealed class RequestCorrelationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestCorrelationMiddleware> _logger;
    private readonly ISystemEventLogger _events;

    public RequestCorrelationMiddleware(
        RequestDelegate next,
        ILogger<RequestCorrelationMiddleware> logger,
        ISystemEventLogger events)
    {
        _next = next;
        _logger = logger;
        _events = events;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = RequestCorrelation.Resolve(context);
        context.Items[RequestCorrelation.ItemKey] = correlationId;
        context.TraceIdentifier = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[RequestCorrelation.HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (_logger.BeginScope(new Dictionary<string, object> { [RequestCorrelation.ScopeKey] = correlationId }))
        {
            var roomsRequest = context.Request.Path.StartsWithSegments("/api/rooms");
            var clock = roomsRequest ? System.Diagnostics.Stopwatch.StartNew() : null;
            if (roomsRequest)
            {
                _logger.LogInformation(
                    "rooms request start {CorrelationId} {Method} {Path}",
                    correlationId,
                    context.Request.Method,
                    context.Request.Path.Value);
            }

            await _next(context);
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                _events.LogSuccess(
                    "HTTP_REQUEST",
                    $"{context.Request.Method} {context.Request.Path} {context.Response.StatusCode}");
            }

            if (roomsRequest && clock is not null)
            {
                clock.Stop();
                _logger.LogInformation(
                    "rooms request end {CorrelationId} {Method} {Path} {StatusCode} {ElapsedMilliseconds} ms",
                    correlationId,
                    context.Request.Method,
                    context.Request.Path.Value,
                    context.Response.StatusCode,
                    clock.ElapsedMilliseconds);
            }
        }
    }
}
