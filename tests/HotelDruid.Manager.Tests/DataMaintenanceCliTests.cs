using System.Net;
using System.Text;
using System.Text.Json;
using HotelDruid.Manager;

namespace HotelDruid.Manager.Tests;

public sealed class DataMaintenanceCliTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string ResponseBody { get; set; } = "{\"completed\":true,\"expiredBookingsRemoved\":3}";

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
    public void CliArgs_Parse_ignores_data_maintenance_options()
    {
        var parsed = CliArgs.Parse([
            "data-maintenance", "--url", "https://desk.local", "--token", "pat_123",
            "--batch-size", "25", "--resume-token", "chk_abc", "--dry-run"
        ]);
        Assert.Equal("data-maintenance", parsed.Command);
        Assert.Null(parsed.House);
        Assert.Equal("25", CliArgs.Option(["data-maintenance", "--batch-size", "25"], "--batch-size"));
        Assert.Equal("chk_abc", CliArgs.Option(["data-maintenance", "--resume-token", "chk_abc"], "--resume-token"));
        Assert.True(CliArgs.HasFlag(["data-maintenance", "--dry-run"], "--dry-run"));
        Assert.False(CliArgs.HasFlag(["data-maintenance"], "--dry-run"));
    }

    [Fact]
    public async Task DataMaintenanceCli_posts_json_with_bearer_pat_and_cli_trigger()
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler);

        var body = await DataMaintenanceCli.RunAsync(
            http, "https://desk.local/", "pat_secret",
            dryRun: true, batchSize: 40, resumeToken: "chk_001");

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://desk.local/api/maintenance/run", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization?.Scheme);
        Assert.Equal("pat_secret", handler.LastRequest.Headers.Authorization?.Parameter);
        Assert.Contains("\"expiredBookingsRemoved\":3", body);

        using var doc = JsonDocument.Parse(handler.LastBody!);
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.Equal(40, doc.RootElement.GetProperty("batchSize").GetInt32());
        Assert.Equal("chk_001", doc.RootElement.GetProperty("resumeToken").GetString());
        Assert.Equal("cli", doc.RootElement.GetProperty("trigger").GetString());
    }

    [Fact]
    public async Task DataMaintenanceCli_refuses_missing_url_or_pat()
    {
        using var http = new HttpClient(new CapturingHandler());

        await Assert.ThrowsAsync<InvalidOperationException>(() => DataMaintenanceCli.RunAsync(http, "", "pat_secret"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DataMaintenanceCli.RunAsync(http, "https://desk.local", ""));
    }

    [Fact]
    public async Task DataMaintenanceCli_throws_on_non_success_response()
    {
        var handler = new CapturingHandler { Status = HttpStatusCode.Forbidden, ResponseBody = "Admin only" };
        using var http = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DataMaintenanceCli.RunAsync(http, "https://desk.local", "pat_secret"));
        Assert.Contains("403", ex.Message);
    }
}
