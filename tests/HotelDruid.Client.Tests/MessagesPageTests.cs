using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests.Integration.Pages;

public class MessagesPageTests : BunitContext
{
    public MessagesPageTests()
    {
        Services.AddClientLocalizationTestSupport();
        var notes = new Mock<IMessageApiService>();
        notes.Setup(x => x.GetMessagesAsync(It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new List<MessageApiDto>());
        Services.AddScoped(_ => notes.Object);
        var client = new HttpClient(new DispatchListHandler()) { BaseAddress = new Uri("http://localhost/") };
        Services.AddScoped(_ => client);
    }

    [Fact]
    public void A_ready_invoice_can_be_opened_and_marked_processed()
    {
        var component = Render<Messages>();

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("Open the mail file, send it from your own mail program");
            component.Markup.Should().Contain("guest@example.com");
            component.Markup.Should().Contain("Open mail");
            component.Markup.Should().Contain("Mark processed");
            component.Markup.Should().Contain("Select a desk note to see it.");
        });
    }

    private sealed class DispatchListHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string json = """[{"id":"m1","direction":"out","channel":"email","to":"guest@example.com","subject":"Invoice 2026-00042","status":"ready","invoiceNumber":"2026-00042"}]""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
