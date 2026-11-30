using System.Net;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using IndexPage = HotelDruid.Client.Pages.Index;

namespace HotelDruid.Client.Tests;

public class DeskScreenAccessTests
{
    [Fact]
    public void Home_hides_cards_whose_read_is_refused_and_keeps_the_rest()
    {
        using var context = new BunitContext();
        context.Services.AddClientLocalizationTestSupport();
        context.JSInterop.Mode = JSRuntimeMode.Loose;

        var rooms = new Mock<IRoomApiService>();
        rooms.Setup(x => x.GetRoomsAsync()).ReturnsAsync(
        [
            new RoomDto("room-1", "Room 1", 2, 1, "A", 1, 0, true)
        ]);
        context.Services.AddScoped(_ => rooms.Object);

        var http = new HttpClient(new RefusingHomeHandler()) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddScoped(_ => http);

        var page = context.Render<IndexPage>();

        page.WaitForAssertion(() =>
        {
            Assert.True(IsWithheld(page, "Index.Feature.Clients.Title"));
            Assert.True(IsWithheld(page, "Index.Feature.Warehouses.Title"));
            Assert.True(IsWithheld(page, "Index.Feature.Tariffs.Title"));
            Assert.False(IsWithheld(page, "Index.Feature.Reservations.Title"));
            Assert.False(IsWithheld(page, "DashboardRooms.Title"));
            Assert.False(IsWithheld(page, "Index.Feature.Inventory.Title"));
        });
    }

    private static bool IsWithheld(IRenderedComponent<IndexPage> page, string title)
    {
        var heading = page.FindAll(".dashboard-widget h5")
            .Single(item => item.TextContent.Contains(title, StringComparison.Ordinal));
        var card = heading.ParentElement;
        while (card is not null && !card.ClassList.Contains("dashboard-widget"))
            card = card.ParentElement;
        var column = card?.ParentElement;
        return column?.ClassList.Contains("d-none") == true;
    }

    private sealed class RefusingHomeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path is "/api/clients" or "/api/warehouses" or "/api/tariffs" or "/api/assets")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));

            if (path is "/api/system/setup/status")
                return Json(new { requiresSetup = false, reason = "configured" });

            if (path.StartsWith("/api/bookings", StringComparison.OrdinalIgnoreCase)
                || path is "/api/rooms" or "/api/inventory" or "/api/status" or "/api/system/configuration")
                return Json(Array.Empty<object>());

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(object body)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(body);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
