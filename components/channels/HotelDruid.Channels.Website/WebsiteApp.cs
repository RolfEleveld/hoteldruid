namespace HotelDruid.Channels.Host;

/// <summary>
/// Hotel website widget host. It serves the booking page and posts quotes and
/// stay requests to the hosted agent.
/// </summary>
public static class WebsiteApp
{
    public static WebApplication Build(string[] args, WebsiteServeOptions? options = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        options ??= HotelDruid.Channels.Website.WebsiteProgram.ReadServeOptions(args, builder.Configuration);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(new WebsiteHostClient(options));

        var app = builder.Build();
        app.MapGet("/health", () => Results.Ok(new { ok = true, role = "website-widget" }));
        app.MapGet("/widget", WidgetPage);
        app.MapGet("/book", WidgetPage);
        app.MapGet("/widget/embed.js", () => Results.Text(HostWidget.EmbedScript(), "application/javascript; charset=utf-8"));
        app.MapGet("/api/widget/quotes", QuoteAsync);
        app.MapGet("/api/host/widget/quotes", QuoteAsync);
        app.MapPost("/api/widget/requests", RequestAsync);
        app.MapPost("/api/host/widget/requests", RequestAsync);
        return app;
    }

    private static IResult WidgetPage(HttpContext context)
        => Results.Content(HostWidget.Page(HostWidget.Read(context.Request)), "text/html; charset=utf-8");

    private static async Task<IResult> QuoteAsync(HttpContext context, WebsiteHostClient client)
    {
        var (status, body, contentType) = await client.QuoteAsync(
            context.Request.QueryString.Value,
            context.Request.Headers.Authorization.ToString(),
            context.RequestAborted);
        return Results.Content(body, contentType, statusCode: status);
    }

    private static async Task<IResult> RequestAsync(HttpContext context, WebsiteHostClient client)
    {
        using var reader = new StreamReader(context.Request.Body);
        var json = await reader.ReadToEndAsync(context.RequestAborted);
        var (status, body, contentType) = await client.RequestAsync(
            json,
            context.Request.Headers.Authorization.ToString(),
            context.RequestAborted);
        return Results.Content(body, contentType, statusCode: status);
    }
}
