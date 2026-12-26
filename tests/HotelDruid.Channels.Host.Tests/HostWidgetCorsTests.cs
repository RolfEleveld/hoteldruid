using System.Net;

namespace HotelDruid.Channels.Host.Tests;

public class HostWidgetCorsTests
{
    [Fact]
    public async Task Configured_widget_origins_receive_cors_headers()
    {
        await using var host = await HostTestContext.StartAsync(settings =>
        {
            settings["HostAllowedWidgetOrigins"] = "https://villa-annunziata.example,https://book.example";
            settings["HostWebFormLimit"] = "20";
        });
        using var client = host.Factory.CreateClient();
        using var allowed = new HttpRequestMessage(HttpMethod.Options, "/api/widget/quotes");
        allowed.Headers.TryAddWithoutValidation("Origin", "https://villa-annunziata.example");
        allowed.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
        var preflight = await client.SendAsync(allowed);
        Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
        Assert.Equal("https://villa-annunziata.example", preflight.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var get = new HttpRequestMessage(HttpMethod.Get, "/widget");
        get.Headers.TryAddWithoutValidation("Origin", "https://book.example");
        var page = await client.SendAsync(get);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("https://book.example", page.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var denied = new HttpRequestMessage(HttpMethod.Get, "/widget");
        denied.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        var blocked = await client.SendAsync(denied);
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.False(blocked.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
