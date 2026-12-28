using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelDruid.Client.Tests;

public class PerformancePageTests : BunitContext
{
    [Fact]
    public void Performance_toggles_between_overview_and_room_timeline()
    {
        var handler = Register(admin: true);
        var page = Render<Performance>();

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=performance-view-overview]").Should().NotBeNull();
            page.Markup.Should().Contain("Performance.Occupancy");
            page.FindAll("[data-testid=room-timeline]").Should().BeEmpty();
        });

        page.Find("[data-testid=performance-view-timeline]").Click();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=room-timeline]").Should().NotBeNull();
            page.Find("[data-testid=room-timeline-left]").Should().NotBeNull();
            page.Find("[data-testid=room-timeline-kpis]").Should().NotBeNull();
            page.Find("[data-testid=room-timeline-stacked]").Should().NotBeNull();
            page.Find("[data-testid=room-timeline-trend]").Should().NotBeNull();
            page.Find("[data-testid=room-timeline-comparison]").Should().NotBeNull();
            page.Find("[data-testid=room-timeline-drilldown]").Should().NotBeNull();
            page.Markup.Should().Contain("Rewire floor");
        });

        page.Find("[data-testid=performance-view-overview]").Click();
        page.WaitForAssertion(() => page.FindAll("[data-testid=room-timeline]").Should().BeEmpty());
        handler.Requested.Should().Contain(uri => uri.Contains("/api/reports/performance/rooms", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Room_timeline_filters_and_room_selection_reload_the_right_panel()
    {
        var handler = Register(admin: true);
        var page = Render<Performance>();
        page.WaitForAssertion(() => page.Find("[data-testid=performance-view-timeline]").Should().NotBeNull());
        page.Find("[data-testid=performance-view-timeline]").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=timeline-building]").Should().NotBeNull());

        page.Find("[data-testid=timeline-building]").Change("A");
        page.WaitForAssertion(() => handler.Requested.Should().Contain(uri => uri.Contains("building=A", StringComparison.OrdinalIgnoreCase)));

        page.Find("[data-testid=timeline-floor]").Change("2");
        page.WaitForAssertion(() => handler.Requested.Should().Contain(uri => uri.Contains("floor=2", StringComparison.OrdinalIgnoreCase)));

        page.Find("[data-testid=timeline-granularity]").Change("week");
        page.WaitForAssertion(() => handler.Requested.Should().Contain(uri => uri.Contains("granularity=week", StringComparison.OrdinalIgnoreCase)));

        page.Find("[data-testid=timeline-clear]").Click();
        page.WaitForAssertion(() => handler.Requested.Should().Contain(uri => uri.Contains("roomIds=", StringComparison.OrdinalIgnoreCase)));

        page.Find("[data-testid=timeline-select-all]").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=room-timeline-kpis]").TextContent.Should().Contain("Performance.RoomRevenue"));
    }

    [Fact]
    public void Admin_view_shows_db_tiles_and_non_admin_hides_them()
    {
        Register(admin: true);
        var adminPage = Render<Performance>();
        adminPage.WaitForAssertion(() => adminPage.Find("[data-testid=performance-view-timeline]").Should().NotBeNull());
        adminPage.Find("[data-testid=performance-view-timeline]").Click();
        adminPage.WaitForAssertion(() =>
        {
            adminPage.Find("[data-testid=kpi-dbi]").Should().NotBeNull();
            adminPage.Find("[data-testid=kpi-dbii]").Should().NotBeNull();
        });
    }

    [Fact]
    public void Non_admin_view_hides_db_tiles()
    {
        Register(admin: false);
        var page = Render<Performance>();
        page.WaitForAssertion(() => page.Find("[data-testid=performance-view-timeline]").Should().NotBeNull());
        page.Find("[data-testid=performance-view-timeline]").Click();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=room-timeline-kpis]").Should().NotBeNull();
            page.FindAll("[data-testid=kpi-dbi]").Should().BeEmpty();
            page.FindAll("[data-testid=kpi-dbii]").Should().BeEmpty();
        });
    }

    private PerformanceHandler Register(bool admin)
    {
        Services.AddClientLocalizationTestSupport();
        JSInterop.Mode = JSRuntimeMode.Loose;
        var handler = new PerformanceHandler(admin);
        Services.AddScoped(_ => new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return handler;
    }

    private sealed class PerformanceHandler : HttpMessageHandler
    {
        private readonly bool _admin;
        public List<string> Requested { get; } = [];

        public PerformanceHandler(bool admin) => _admin = admin;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri?.PathAndQuery ?? "";
            Requested.Add(uri);
            if (uri.StartsWith("/api/reports/performance/rooms", StringComparison.OrdinalIgnoreCase))
                return Json(Timeline(_admin, uri));
            if (uri.StartsWith("/api/reports/performance", StringComparison.OrdinalIgnoreCase))
                return Json(Overview());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(object body)
        {
            var json = JsonSerializer.Serialize(body);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }

        private static PerformanceReportDto Overview() => new(
            "Hotel",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 2, 1),
            2, 0.5m, 100, 0, 0, 10, 20, 1, 2, 50, 25, 1,
            [new PerformanceYearDto(2026, 100, 0, 0, 10, 20, 1, 0.5m, 10, 5)],
            [new RoomProductivityDto("101", 10, 20, 1, 100, 0.5m, 10)],
            [new RoomYearDto("101", 2026, 10, 20, 1, 100, 0.5m, 10, 5, null, null, null)],
            []);

        private static RoomPerformanceTimelineDto Timeline(bool admin, string uri)
        {
            var rooms = new List<RoomPerformanceRoomDto>
            {
                new("r1", "101", "A", "1", 2, "S", "clean", 0.5m, 200),
                new("r2", "201", "A", "2", 2, "S", "clean", 0.2m, 80)
            };
            if (uri.Contains("floor=2", StringComparison.OrdinalIgnoreCase))
                rooms = rooms.Where(r => r.FloorNumber == "2").ToList();
            if (uri.Contains("building=B", StringComparison.OrdinalIgnoreCase))
                rooms = [];

            decimal? dbI = admin ? 40 : null;
            decimal? dbII = admin ? 10 : null;
            return new RoomPerformanceTimelineDto(
                new DateOnly(2026, 6, 1),
                new DateOnly(2026, 7, 1),
                uri.Contains("granularity=week", StringComparison.OrdinalIgnoreCase) ? "week" : "month",
                admin,
                ["A", "B"],
                ["1", "2"],
                rooms,
                new RoomPerformanceKpiDto(280, 0.4m, 90, 40, 8, 2, 1, 1, 10, 18, dbI, dbII, admin ? 14 : null),
                [new RoomPerformanceBucketDto(new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1), "2026-06", 8, 2, 1, 1, 10, 280, 0.4m, dbI, dbII)],
                rooms.Select(room => new RoomPerformanceComparisonDto(room.Id, room.Name, room.HouseNumber, room.FloorNumber, 4, 1, 0, 0, 5, room.Revenue, room.Occupancy, 50, 20, dbI, dbII)).ToList(),
                [new RoomPerformanceStayDto("m1", "r1", "101", new DateOnly(2026, 6, 2), new DateOnly(2026, 6, 5), "Renovation", "Maintenance", "Renovation", "Rewire floor", 0, null, null, false)]);
        }
    }
}
