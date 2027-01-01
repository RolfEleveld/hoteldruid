using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelDruid.Client.Tests.Integration.Pages;

internal sealed class EventsPageMockHandler : HttpMessageHandler
{
    public int CreateCalls { get; private set; }
    public int RetryCalls { get; private set; }
    public List<EventSubscriptionDto> Subscriptions { get; } =
    [
        new("sub_1", "Accounting Hook", ["invoice.issued"], "webhook", "json", "https://acct.example/hook", true, true, 5, DateTime.UtcNow, DateTime.UtcNow)
    ];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = Uri.UnescapeDataString(request.RequestUri?.AbsolutePath ?? string.Empty);

        if (request.Method == HttpMethod.Get && path == "/api/events/types")
            return JsonOk(IntegrationEventTypes.Core.ToList());

        if (request.Method == HttpMethod.Get && path == "/api/events/formats")
            return JsonOk(new List<EventFormatDescriptor>
            {
                new("json", "application/json; charset=utf-8", "JSON"),
                new("xml", "application/xml; charset=utf-8", "XML"),
                new("csv", "text/csv; charset=utf-8", "CSV")
            });

        if (request.Method == HttpMethod.Get && path == "/api/events/subscriptions")
            return JsonOk(Subscriptions);

        if (request.Method == HttpMethod.Post && path == "/api/events/subscriptions")
        {
            CreateCalls++;
            var created = new EventSubscriptionDto("sub_2", "New Sub", ["booking.*"], "pull", "json", null, false, true, 5, DateTime.UtcNow, DateTime.UtcNow);
            Subscriptions.Add(created);
            return JsonOk(created, HttpStatusCode.Created);
        }

        if (request.Method == HttpMethod.Get && path == "/api/events/deliveries")
            return JsonOk(new List<EventDeliveryDto>
            {
                new("dlv_1", "evt_1", "invoice.issued", "sub_1", "Accounting Hook", "https://acct.example/hook", "json", "failed", 1, 5, 503, "HTTP 503", DateTime.UtcNow, DateTime.UtcNow, null)
            });

        if (request.Method == HttpMethod.Post && path == "/api/events/deliveries/retry")
        {
            RetryCalls++;
            return JsonOk(new RetryDeliveriesResult(false, "ui", DateTime.UtcNow, 1, 1, 1, 0, 0, []));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static Task<HttpResponseMessage> JsonOk<T>(T payload, HttpStatusCode status = HttpStatusCode.OK)
        => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        });
}

public sealed class EventsPageTests : BunitContext
{
    [Fact]
    public void Events_page_renders_subscriptions_deliveries_and_triggers_retry()
    {
        var handler = new EventsPageMockHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(new EventsApiService(http));
        Services.AddLocalization();

        var cut = Render<Events>();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Accounting Hook");
            cut.Markup.Should().Contain("invoice.issued");
            cut.Markup.Should().Contain("HTTP 503");
        });

        var retryButtons = cut.FindAll("button").Where(b => b.TextContent.Contains("Retry", StringComparison.OrdinalIgnoreCase)).ToList();
        retryButtons.Should().NotBeEmpty();
        retryButtons.Last().Click();

        cut.WaitForAssertion(() =>
        {
            handler.RetryCalls.Should().Be(1);
        });
    }
}
