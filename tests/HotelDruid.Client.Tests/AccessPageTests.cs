using System.Net;
using System.Text;
using Bunit;
using HotelDruid.Client.Pages;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelDruid.Client.Tests;

public class AccessPageTests
{
    [Fact]
    public void Access_lists_the_newest_caller_first_and_shows_pending()
    {
        using var context = new BunitContext();
        context.Services.AddClientLocalizationTestSupport();
        context.JSInterop.Mode = JSRuntimeMode.Loose;

        var http = new HttpClient(new AccessHandler()) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddScoped(_ => http);

        var page = context.Render<Access>();
        page.WaitForAssertion(() =>
        {
            Assert.Contains("new.clerk", page.Markup);
            Assert.Contains("Pending", page.Markup);
            var first = page.Find("tbody tr td");
            Assert.Contains("new.clerk", first.TextContent);
        });
    }

    private sealed class AccessHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/access/principals")
            {
                const string json = """
                    [
                      {"Id":"a1","Username":"new.clerk","Kind":"person","Email":"clerk@hotel.test","Status":"Pending","LastSeenAt":"2026-12-21T12:41:02Z","Roles":[]},
                      {"Id":"a2","Username":"older.admin","Kind":"person","Status":"Admin (environment)","LastSeenAt":"2026-12-20T12:41:02Z","Roles":["administrator"],"BootstrapSource":"env"}
                    ]
                    """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
