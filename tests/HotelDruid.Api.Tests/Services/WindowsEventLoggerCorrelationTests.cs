using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HotelDruid.Api.Services.Tests;

public class WindowsEventLoggerCorrelationTests
{
    [Fact]
    public void FormatStructuredEvent_IncludesCorrelationId_WhenHttpContextIsPresent()
    {
        var sink = new CapturingSink();
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext()
        };
        accessor.HttpContext.Items[RequestCorrelation.ItemKey] = "corr-unit-1";
        var logger = new WindowsEventLogger(NullLogger<WindowsEventLogger>.Instance, accessor, sink);

        logger.LogDataOperation("CREATE", "rooms", "room-1", "101", "clerk");

        var payload = Assert.Single(sink.Events);
        using var document = JsonDocument.Parse(payload.Json);
        Assert.Equal("corr-unit-1", document.RootElement.GetProperty("CorrelationId").GetString());
        Assert.Equal("DATA_OPERATION", document.RootElement.GetProperty("EventType").GetString());
        Assert.Equal(3001, payload.EventId);
    }

    [Fact]
    public void FormatStructuredEvent_LeavesCorrelationEmpty_OutsideARequest()
    {
        var sink = new CapturingSink();
        var logger = new WindowsEventLogger(NullLogger<WindowsEventLogger>.Instance, sink: sink);

        logger.LogSuccess("startup");

        var payload = Assert.Single(sink.Events);
        using var document = JsonDocument.Parse(payload.Json);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("CorrelationId").ValueKind);
    }

    [Fact]
    public async Task HttpRequest_PropagatesCorrelationHeader_IntoWindowsEventLogger()
    {
        var root = Path.Combine(Path.GetTempPath(), "event-correlation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var sink = new CapturingSink();
        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("DataRoot", root);
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ISystemEventSink>();
                    services.AddSingleton<ISystemEventSink>(sink);
                });
            });
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add(RequestCorrelation.HeaderName, "corr-http-42");

            var response = await client.GetAsync("/api/rooms");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("corr-http-42", response.Headers.GetValues(RequestCorrelation.HeaderName).Single());
            Assert.Contains(sink.Events, entry =>
            {
                using var document = JsonDocument.Parse(entry.Json);
                return document.RootElement.TryGetProperty("CorrelationId", out var correlation)
                    && correlation.GetString() == "corr-http-42"
                    && document.RootElement.GetProperty("EventType").GetString() == "SUCCESS";
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private sealed class CapturingSink : ISystemEventSink
    {
        public ConcurrentBag<(int EventId, string Json)> Events { get; } = new();

        public void Write(LogLevel level, int eventId, string formattedEvent)
            => Events.Add((eventId, formattedEvent));
    }
}
