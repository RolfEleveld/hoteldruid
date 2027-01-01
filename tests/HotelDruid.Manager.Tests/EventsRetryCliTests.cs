using System.Net;
using System.Text;
using System.Text.Json;
using HotelDruid.Manager;

namespace HotelDruid.Manager.Tests;

public sealed class EventsRetryCliTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string ResponseBody { get; set; } = "{\"attempted\":2,\"delivered\":2,\"failed\":0}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content is not null)
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public void CliArgs_Parse_ignores_events_retry_options()
    {
        var parsed = CliArgs.Parse([
            "events-retry", "--url", "https://desk.local", "--token", "pat_123",
            "--subscription", "sub_1", "--delivery", "dlv_2", "--limit", "50", "--dry-run"
        ]);
        Assert.Equal("events-retry", parsed.Command);
        Assert.Null(parsed.House);
        Assert.Equal("sub_1", CliArgs.Option(["events-retry", "--subscription", "sub_1"], "--subscription"));
        Assert.Equal("dlv_2", CliArgs.Option(["events-retry", "--delivery", "dlv_2"], "--delivery"));
        Assert.Equal("50", CliArgs.Option(["events-retry", "--limit", "50"], "--limit"));
        Assert.True(CliArgs.HasFlag(["events-retry", "--dry-run"], "--dry-run"));
    }

    [Fact]
    public async Task EventsRetryCli_posts_json_with_bearer_pat_and_cli_trigger()
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler);

        var body = await EventsRetryCli.RunAsync(
            http, "https://desk.local/", "pat_events",
            subscriptionId: "sub_abc", deliveryId: null, limit: 25, dryRun: true);

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://desk.local/api/events/deliveries/retry", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal("Basic", handler.LastRequest.Headers.Authorization?.Scheme);
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(handler.LastRequest.Headers.Authorization!.Parameter!));
        Assert.Equal(":pat_events", decoded);
        Assert.Contains("\"delivered\":2", body);

        using var doc = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("sub_abc", doc.RootElement.GetProperty("subscriptionId").GetString());
        Assert.Equal(25, doc.RootElement.GetProperty("limit").GetInt32());
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.Equal("cli", doc.RootElement.GetProperty("trigger").GetString());
    }

    [Fact]
    public async Task EventsRetryCli_refuses_missing_url_or_pat()
    {
        using var http = new HttpClient(new CapturingHandler());

        await Assert.ThrowsAsync<InvalidOperationException>(() => EventsRetryCli.RunAsync(http, "", "pat_events"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => EventsRetryCli.RunAsync(http, "https://desk.local", ""));
    }

    [Fact]
    public async Task EventsRetryCli_throws_on_non_success_response()
    {
        var handler = new CapturingHandler { Status = HttpStatusCode.Forbidden, ResponseBody = "Admin only" };
        using var http = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EventsRetryCli.RunAsync(http, "https://desk.local", "pat_events"));
        Assert.Contains("403", ex.Message);
    }
}
