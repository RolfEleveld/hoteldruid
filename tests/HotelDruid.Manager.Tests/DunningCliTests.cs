using System.Net;
using System.Text;
using HotelDruid.Manager;

namespace HotelDruid.Manager.Tests;

public sealed class DunningCliTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string ResponseBody { get; set; } = """{"asOf":"2026-06-26","evaluatedCount":1,"issuedCount":1,"skippedPausedCount":0}""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public void CliArgs_Parse_ignores_dunning_option_values()
    {
        var parsed = CliArgs.Parse(["dunning-run", "--url", "https://desk.local", "--token", "pat_123", "--property", "villa"]);
        Assert.Equal("dunning-run", parsed.Command);
        Assert.Null(parsed.House);
        Assert.Equal("https://desk.local", CliArgs.Option(["dunning-run", "--url", "https://desk.local"], "--url"));
    }

    [Fact]
    public async Task DunningCli_posts_with_bearer_pat_and_returns_response()
    {
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler);

        var body = await DunningCli.RunAsync(http, "https://desk.local/", "pat_secret", "villa");

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://desk.local/api/billing/dunning/run?propertyId=villa", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Equal("pat_secret", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.Contains("issuedCount", body);
    }

    [Fact]
    public async Task DunningCli_refuses_missing_url_or_pat()
    {
        using var http = new HttpClient(new CaptureHandler());
        await Assert.ThrowsAsync<InvalidOperationException>(() => DunningCli.RunAsync(http, "", "pat_secret"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DunningCli.RunAsync(http, "https://desk.local", ""));
    }
}
