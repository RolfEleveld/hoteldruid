using System.Net;
using System.Text;
using HotelDruid.Manager;

namespace HotelDruid.Manager.Tests;

public sealed class ComplianceRunCliTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"countryCode\":\"IT\",\"results\":[]}", Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task ComplianceRunCli_posts_run_due_with_basic_pat_and_as_of_date()
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler);

        var result = await ComplianceRunCli.RunAsync(http, "https://hotel.local/", "hd_pat_test", "it", "2027-03-15");

        Assert.Contains("\"countryCode\":\"IT\"", result);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://hotel.local/api/compliance/IT/run-due", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal("Basic", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Contains("2027-03-15", handler.LastBody!);
    }

    [Fact]
    public async Task ComplianceRunCli_requires_url_and_token()
    {
        using var http = new HttpClient(new CapturingHandler());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ComplianceRunCli.RunAsync(http, "", "tok", "IT"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ComplianceRunCli.RunAsync(http, "https://hotel.local", "", "IT"));
    }

    [Fact]
    public async Task ComplianceRunCli_posts_rt_z_report_with_basic_pat_and_date()
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler);

        var result = await ComplianceRunCli.RunRtZReportAsync(http, "https://hotel.local/", "hd_pat_test", "2027-05-02");

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://hotel.local/api/compliance/it/rt/z-report", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal("Basic", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Contains("2027-05-02", handler.LastBody!);
        Assert.NotNull(result);
    }
}
