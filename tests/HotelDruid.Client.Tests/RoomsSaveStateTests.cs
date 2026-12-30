using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests;

public class RoomsSaveStateTests : BunitContext
{
    [Fact]
    public async Task A_late_change_and_tariff_load_after_save_leave_the_badge_saved()
    {
        var assignments = new TaskCompletionSource<List<TariffAssignmentDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RoomsSaveHandler();
        Services.AddSingleton(new AccessMode(enforced: false));
        Services.AddClientLocalizationTestSupport();
        Services.AddScoped(_ => new Mock<Microsoft.JSInterop.IJSRuntime>().Object);
        Services.AddScoped(_ => new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        var rooms = new Mock<IRoomApiService>();
        rooms.Setup(service => service.GetRoomsAsync()).ReturnsAsync([]);
        Services.AddScoped(_ => rooms.Object);
        var tariffs = new Mock<ITariffAssignmentApiService>();
        tariffs.Setup(service => service.GetAssignmentsAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(assignments.Task);
        Services.AddScoped(_ => tariffs.Object);
        var bookings = new Mock<IBookingApiService>();
        bookings.Setup(service => service.ListAsync(It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync([]);
        Services.AddScoped(_ => bookings.Object);

        var component = Render<Rooms>();
        component.FindAll(".list-group-item").First(item => item.TextContent.Contains("01.01")).Click();
        var comments = component.Find("textarea");
        comments.Input("saved after a late event");
        comments.Change("saved after a late event");
        component.Find("button.btn-primary").Click();

        component.WaitForAssertion(() => component.Find(".status-badge").TextContent.Should().Contain("Saved"));

        assignments.SetResult([]);
        component.Find("textarea").Change("saved after a late event");
        await Task.Delay(1600);

        component.WaitForAssertion(() =>
        {
            component.Find(".status-badge").TextContent.Should().Contain("Saved");
            component.Find(".status-badge").TextContent.Should().NotContain("Unsaved changes");
        });
        handler.PutCount.Should().Be(1);
    }

    private sealed class RoomsSaveHandler : HttpMessageHandler
    {
        public int PutCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.ToString() ?? "";
            if (request.Method == HttpMethod.Get && path.Contains("/api/rooms"))
            {
                return Json("[{\"id\":\"r1\",\"name\":\"01.01\",\"capacity\":2,\"comments\":\"\"}]");
            }

            if (request.Method == HttpMethod.Put && path.Contains("/api/rooms/r1"))
            {
                PutCount++;
                var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
                using var document = JsonDocument.Parse(body);
                var comments = document.RootElement.TryGetProperty("comments", out var value) ? value.GetString() : "";
                return Json("{\"id\":\"r1\",\"name\":\"01.01\",\"capacity\":2,\"comments\":" + JsonSerializer.Serialize(comments) + "}");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string body)
            => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
