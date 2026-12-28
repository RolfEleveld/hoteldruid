using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using RoomDto = HotelDruid.Client.Services.RoomDto;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests;

public class TariffsPageTests : BunitContext
{
    private readonly Mock<ITariffApiService> _tariffs = new();
    private readonly Mock<ITariffAssignmentApiService> _assignments = new();
    private readonly Mock<ITariffSeasonApiService> _seasons = new();
    private readonly Mock<ITariffPlanningApiService> _planning = new();
    private readonly Mock<IRoomApiService> _rooms = new();

    public TariffsPageTests()
    {
        Services.AddClientLocalizationTestSupport();
        Services.AddSingleton(new AccessMode(enforced: false));
        JSInterop.Mode = JSRuntimeMode.Loose;

        _tariffs.Setup(s => s.GetTariffsAsync()).ReturnsAsync(
        [
            new TariffDto("t1", "Rack Rate", "Standard", "AnyDay", null, null, 120, 10, 1, true, "Room", null),
            new TariffDto("t2", "Booking Rate", null, "AnyDay", null, null, 110, null, 0, true, "Room", null)
        ]);
        _rooms.Setup(s => s.GetRoomsAsync()).ReturnsAsync(
        [
            new RoomDto("r1", "101", 2, 1, "A", 0, 0, true, null, "Quiet"),
            new RoomDto("r2", "102", 3, 1, "A")
        ]);
        _assignments.Setup(s => s.GetAssignmentsAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((string? tariffId, string? _) =>
                tariffId == "t1"
                    ? [new TariffAssignmentDto("a1", "t1", "Room", "r1", null)]
                    : []);
        _seasons.Setup(s => s.GetSeasonsAsync(It.IsAny<string>())).ReturnsAsync([]);
        _planning.Setup(s => s.GetRelationshipsAsync()).ReturnsAsync(
        [
            new TariffRelationshipDto("t1", true, false, "Booker",
                [new TariffBookerLinkDto("b1", "Agency Nord", 12, 5)], []),
            new TariffRelationshipDto("t2", false, true, "Channel",
                [], [new TariffChannelLinkDto("booking.com", "Booking.com", "o1", "OTA rack")])
        ]);
        _planning.Setup(s => s.GetRelationshipAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => id == "t2"
                ? new TariffRelationshipDto("t2", false, true, "Channel", [], [new TariffChannelLinkDto("booking.com", "Booking.com", "o1", "OTA rack")])
                : new TariffRelationshipDto("t1", true, false, "Booker", [new TariffBookerLinkDto("b1", "Agency Nord", 12, 5)], []));
        _planning.Setup(s => s.GetCoverageAsync(It.IsAny<string>()))
            .ReturnsAsync(new TariffCoverageDto("t1",
            [
                new TariffCoverageHorizonDto("370-night", 370, 370, 0, 100, []),
                new TariffCoverageHorizonDto("18-month", 540, 500, 40, 92.6m, []),
                new TariffCoverageHorizonDto("24-month", 730, 700, 30, 95.9m, [])
            ]));
        _planning.Setup(s => s.GetOverviewAsync()).ReturnsAsync(
        [
            new TariffOverviewRowDto("t1", "Rack Rate", 120, true,
                new TariffRelationshipDto("t1", true, false, "Booker", [new TariffBookerLinkDto("b1", "Agency Nord", 12, 5)], []),
                new TariffCoverageDto("t1", [new TariffCoverageHorizonDto("370-night", 370, 370, 0, 100, [])]),
                "Green", 40, 20, 200),
            new TariffOverviewRowDto("t2", "Booking Rate", 110, true,
                new TariffRelationshipDto("t2", false, true, "Channel", [], [new TariffChannelLinkDto("booking.com", "Booking.com", "o1", "OTA rack")]),
                new TariffCoverageDto("t2", [new TariffCoverageHorizonDto("370-night", 370, 300, 70, 81, [])]),
                "Amber", 10, -4, 90)
        ]);
        _planning.Setup(s => s.GetAnalyticsAsync("t1")).ReturnsAsync(new TariffAnalyticsDto(
            "t1",
            new TariffSumContributionDto(80, 30, 10, 120, 40, 20, 200, 70, 30),
            [
                new TariffMonthPointDto(2027, 1, 10, 4, 2, 20, 8, 3, 8, 3, 1),
                new TariffMonthPointDto(2027, 2, 12, 5, 2, 22, 9, 4, 9, 3, 1)
            ],
            12.5m, 10m, 8m,
            new TariffContributionBreakdownDto(120, 120, 0, 120, 0, 20, 0, 10, 40, 30, 40, 30, 33.3m, 40, 55, 40, "Green", "p1", "Direct",
            [
                new TariffChannelComparisonDto("Direct", "Direct", 120, 0, 40, 30, 33, "Green"),
                new TariffChannelComparisonDto("Booking.com", "Booking.com", 120, 18, 22, 12, 18, "Amber")
            ]),
            new TariffCoverageDto("t1", [new TariffCoverageHorizonDto("370-night", 370, 370, 0, 100, [])]),
            new TariffRelationshipDto("t1", true, false, "Booker", [new TariffBookerLinkDto("b1", "Agency Nord", 12, 5)], [])));
        _planning.Setup(s => s.GetCostProfilesAsync()).ReturnsAsync([]);
        _planning.Setup(s => s.GetChannelCommissionsAsync()).ReturnsAsync(
        [
            new TariffChannelCommissionDto("c1", "Direct", "Direct", 0, 0, 0, null, null)
        ]);
        _planning.Setup(s => s.GetCostOverrideAsync(It.IsAny<string>())).ReturnsAsync((TariffCostOverrideDto?)null);
        _planning.Setup(s => s.PreviewAsync(It.IsAny<TariffContributionPreviewRequest>()))
            .ReturnsAsync(new TariffContributionBreakdownDto(120, 120, 0, 120, 0, 20, 0, 10, 40, 30, 40, 30, 33.3m, 40, 55, 40, "Green", "p1", "Direct", []));
        _planning.Setup(s => s.RollForwardAsync(It.IsAny<string>(), It.IsAny<TariffRollForwardRequest>()))
            .ReturnsAsync(new TariffRollForwardResultDto("t1", 1, 0, ["s2"]));

        Services.AddScoped(_ => _tariffs.Object);
        Services.AddScoped(_ => _assignments.Object);
        Services.AddScoped(_ => _seasons.Object);
        Services.AddScoped(_ => _planning.Object);
        Services.AddScoped(_ => _rooms.Object);
        Services.AddScoped(_ => new HttpClient(new OkMeHandler()) { BaseAddress = new Uri("http://localhost/") });
    }

    [Fact]
    public void Selecting_a_tariff_shows_details_and_available_rooms()
    {
        var page = Render<Tariffs>();
        page.FindAll(".col-md-3, .col-md-6").Count.Should().BeGreaterThanOrEqualTo(3);
        page.Markup.Should().Contain("Rack Rate");
        page.FindAll("button.list-group-item-action").First(b => b.TextContent.Contains("Rack Rate")).Click();
        page.Markup.Should().Contain("Booker-related tariff");
        page.Markup.Should().Contain("Agency Nord");
        page.Markup.Should().Contain("101");
        page.Markup.Should().Contain("Quiet");
        page.Markup.Should().Contain("Contribution margin");
        page.Markup.Should().Contain("Sum DB I");
        page.FindAll("svg.tariff-trend-chart").Should().NotBeEmpty();
    }

    [Fact]
    public void Channel_tariff_details_show_linked_channel()
    {
        var page = Render<Tariffs>();
        page.FindAll("button.list-group-item-action").First(b => b.TextContent.Contains("Booking Rate")).Click();
        page.Markup.Should().Contain("Channel booking tariff");
        page.Markup.Should().Contain("Booking.com");
        page.Markup.Should().Contain("This tariff is not assigned to any room yet.");
    }

    [Fact]
    public void Roll_forward_dialog_posts_the_next_period()
    {
        var page = Render<Tariffs>();
        page.FindAll("button.list-group-item-action").First(b => b.TextContent.Contains("Rack Rate")).Click();
        page.FindAll("button").First(b => b.TextContent.Contains("Roll forward")).Click();
        page.FindAll("button").First(b => b.TextContent.Contains("Add next period")).Click();
        _planning.Verify(s => s.RollForwardAsync("t1", It.IsAny<TariffRollForwardRequest>()), Times.Once);
    }

    private sealed class OkMeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"IsAdministrator\":true,\"Roles\":[\"administrator\"]}", System.Text.Encoding.UTF8, "application/json")
            });
    }
}

public class TariffsPageClerkTests : BunitContext
{
    [Fact]
    public void Clerk_view_hides_contribution_margin_and_trend_lines()
    {
        Services.AddClientLocalizationTestSupport();
        Services.AddSingleton(new AccessMode(enforced: true));
        JSInterop.Mode = JSRuntimeMode.Loose;

        var tariffs = new Mock<ITariffApiService>();
        tariffs.Setup(s => s.GetTariffsAsync()).ReturnsAsync(
        [
            new TariffDto("t1", "Rack Rate", null, "AnyDay", null, null, 120, null, 1, true, "Room", null)
        ]);
        var assignments = new Mock<ITariffAssignmentApiService>();
        assignments.Setup(s => s.GetAssignmentsAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync([new TariffAssignmentDto("a1", "t1", "Room", "r1", null)]);
        var seasons = new Mock<ITariffSeasonApiService>();
        seasons.Setup(s => s.GetSeasonsAsync(It.IsAny<string>())).ReturnsAsync([]);
        var rooms = new Mock<IRoomApiService>();
        rooms.Setup(s => s.GetRoomsAsync()).ReturnsAsync([new RoomDto("r1", "101", 2, 1, null)]);
        var planning = new Mock<ITariffPlanningApiService>();
        planning.Setup(s => s.GetRelationshipsAsync()).ReturnsAsync(
        [
            new TariffRelationshipDto("t1", false, false, "Direct", [], [])
        ]);
        planning.Setup(s => s.GetRelationshipAsync("t1")).ReturnsAsync(new TariffRelationshipDto("t1", false, false, "Direct", [], []));
        planning.Setup(s => s.GetCoverageAsync("t1")).ReturnsAsync(new TariffCoverageDto("t1",
        [
            new TariffCoverageHorizonDto("370-night", 370, 370, 0, 100, [])
        ]));

        Services.AddScoped(_ => tariffs.Object);
        Services.AddScoped(_ => assignments.Object);
        Services.AddScoped(_ => seasons.Object);
        Services.AddScoped(_ => rooms.Object);
        Services.AddScoped(_ => planning.Object);
        Services.AddScoped(_ => new HttpClient(new ClerkMeHandler()) { BaseAddress = new Uri("http://localhost/") });

        var page = Render<Tariffs>();
        page.FindAll("button.list-group-item-action").First(b => b.TextContent.Contains("Rack Rate")).Click();
        page.Markup.Should().Contain("This is a direct tariff.");
        page.Markup.Should().Contain("101");
        page.Markup.Should().NotContain("Contribution margin");
        page.Markup.Should().NotContain("Sum DB I");
        page.FindAll("svg.tariff-trend-chart").Should().BeEmpty();
        planning.Verify(s => s.GetAnalyticsAsync(It.IsAny<string>()), Times.Never);
        planning.Verify(s => s.GetOverviewAsync(), Times.Never);
    }

    private sealed class ClerkMeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"IsAdministrator\":false,\"Roles\":[\"clerk\"]}", System.Text.Encoding.UTF8, "application/json")
            });
    }
}
