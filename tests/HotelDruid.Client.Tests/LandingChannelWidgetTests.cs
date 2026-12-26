using System.Net;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using IndexPage = HotelDruid.Client.Pages.Index;

namespace HotelDruid.Client.Tests.Integration.Pages;

public class LandingChannelWidgetTests
{
    [Fact]
    public void ChannelWidget_IsHidden_WhenChannelManagementIsOff()
    {
        using var context = CreateContext(allowed: false, channels: SampleChannels(), reservations: SampleReservations(), incomingCount: 2);
        var component = context.Render<IndexPage>();

        component.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Dashboard.Channels.Title", component.Markup);
            Assert.DoesNotContain("Dashboard.Widget.VisibleCount.Channels", component.Markup);
            Assert.Contains("Dashboard.Incoming.Title", component.Markup);
        });
    }

    [Fact]
    public void ChannelWidget_ShowsLastThreeBookings_PerActivatedChannel()
    {
        using var context = CreateContext(allowed: true, channels: SampleChannels(), reservations: SampleReservations(), incomingCount: 2);
        var component = context.Render<IndexPage>();

        component.WaitForAssertion(() =>
        {
            var widget = FindWidget(component, "Dashboard.Channels.Title");
            Assert.NotNull(widget);
            Assert.Contains("Stand-in", widget!.TextContent);
            Assert.DoesNotContain("Old OTA", widget.TextContent);

            var standInRows = ChannelRows(widget, "Stand-in");
            Assert.Equal(3, standInRows.Count);
            Assert.Contains(standInRows, row => row.TextContent.Contains("SI-4", StringComparison.Ordinal));
            Assert.Contains(standInRows, row => row.TextContent.Contains("SI-3", StringComparison.Ordinal));
            Assert.Contains(standInRows, row => row.TextContent.Contains("SI-2", StringComparison.Ordinal));
            Assert.DoesNotContain(standInRows, row => row.TextContent.Contains("SI-1", StringComparison.Ordinal));
            Assert.Contains("ABC-123", widget.TextContent);
            Assert.Contains("Dashboard.Channels.StatusIncoming", widget.TextContent);
            Assert.Contains("Dashboard.Channels.StatusConfirmed", widget.TextContent);

            var partnerRows = ChannelRows(widget, "Partner");
            Assert.Single(partnerRows);
            Assert.Contains("PT-1", partnerRows[0].TextContent);
        });
    }

    [Fact]
    public void ChannelWidget_RespectsChangedVisibleCount()
    {
        using var context = CreateContext(allowed: true, channels: SampleChannels(), reservations: SampleReservations(), incomingCount: 1);
        var component = context.Render<IndexPage>();

        component.WaitForAssertion(() =>
        {
            var widget = FindWidget(component, "Dashboard.Channels.Title");
            Assert.NotNull(widget);
            Assert.Equal(3, ChannelRows(widget!, "Stand-in").Count);
        });

        FindWidget(component, "Dashboard.Channels.Title")!
            .QuerySelector("button[title='Dashboard.Widget.Menu']")!
            .Click();

        component.WaitForAssertion(() =>
        {
            var option = FindWidget(component, "Dashboard.Channels.Title")!
                .QuerySelectorAll(".dropdown-menu.show .dropdown-item")
                .First(item => item.TextContent.Trim() == "5");
            option.Click();
        });

        component.WaitForAssertion(() =>
        {
            var widget = FindWidget(component, "Dashboard.Channels.Title");
            Assert.NotNull(widget);
            var standInRows = ChannelRows(widget!, "Stand-in");
            Assert.Equal(4, standInRows.Count);
            Assert.Contains(standInRows, row => row.TextContent.Contains("SI-1", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ChannelWidget_ShowsIncomingWaitingCount_AndReceivedLink()
    {
        using var context = CreateContext(allowed: true, channels: SampleChannels(), reservations: SampleReservations(), incomingCount: 2);
        var component = context.Render<IndexPage>();

        component.WaitForAssertion(() =>
        {
            var widget = FindWidget(component, "Dashboard.Channels.Title");
            Assert.NotNull(widget);
            var countLine = widget!.QuerySelector("p.fw-semibold");
            Assert.NotNull(countLine);
            Assert.StartsWith("2", countLine!.TextContent.Trim());
            var receivedLinks = widget.QuerySelectorAll("a[href='/received']");
            Assert.NotEmpty(receivedLinks);
        });
    }

    [Fact]
    public void ChannelWidget_ShowsEmptyStates_WhenNoActivatedChannelsOrBookings()
    {
        using var emptyChannels = CreateContext(
            allowed: true,
            channels: [new { id = "old", name = "Old OTA", enabled = false }],
            reservations: SampleReservations(),
            incomingCount: 0);
        var emptyPage = emptyChannels.Render<IndexPage>();
        emptyPage.WaitForAssertion(() =>
        {
            var widget = FindWidget(emptyPage, "Dashboard.Channels.Title");
            Assert.NotNull(widget);
            Assert.Contains("Dashboard.Channels.EmptyChannels", widget!.TextContent);
        });

        using var emptyBookings = CreateContext(
            allowed: true,
            channels: [new { id = "stand-in", name = "Stand-in", enabled = true }],
            reservations: [],
            incomingCount: 0);
        var bookingsPage = emptyBookings.Render<IndexPage>();
        bookingsPage.WaitForAssertion(() =>
        {
            var widget = FindWidget(bookingsPage, "Dashboard.Channels.Title");
            Assert.NotNull(widget);
            Assert.Contains("Stand-in", widget!.TextContent);
            Assert.Contains("Dashboard.Channels.EmptyBookings", widget.TextContent);
        });
    }

    private static BunitContext CreateContext(bool allowed, object[] channels, object[] reservations, int incomingCount)
    {
        var context = new BunitContext();
        context.Services.AddClientLocalizationTestSupport();

        var roomApi = new Mock<IRoomApiService>();
        roomApi.Setup(x => x.GetRoomsAsync()).ReturnsAsync(new List<RoomDto>
        {
            new("room-1", "Room 1", 2, 1, "A", 1, 0, true)
        });
        context.Services.AddScoped(_ => roomApi.Object);

        var bookings = Enumerable.Range(1, incomingCount)
            .Select(index => (object)new
            {
                id = $"in-{index}",
                year = 2026,
                clientId = "client-1",
                arrivalDate = "2026-07-01",
                departureDate = "2026-07-03",
                status = "Incoming",
                source = "stand-in"
            })
            .ToArray();

        var http = new HttpClient(new ChannelLandingHandler(allowed, channels, reservations, bookings))
        {
            BaseAddress = new Uri("http://localhost/")
        };
        context.Services.AddScoped(_ => http);
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        return context;
    }

    private static object[] SampleChannels() =>
    [
        new { id = "stand-in", name = "Stand-in", enabled = true },
        new { id = "partner", name = "Partner", enabled = true },
        new { id = "old", name = "Old OTA", enabled = false }
    ];

    private static object[] SampleReservations() =>
    [
        Reservation("stand-in", "SI-1", "Rossi", "waiting", "AAA-111", "2026-06-01T10:00:00Z"),
        Reservation("stand-in", "SI-2", "Bianchi", "confirmed", "ABC-123", "2026-06-02T10:00:00Z"),
        Reservation("stand-in", "SI-3", "Verdi", "waiting", "CCC-333", "2026-06-03T10:00:00Z"),
        Reservation("stand-in", "SI-4", "Neri", "waiting", "DDD-444", "2026-06-04T10:00:00Z"),
        Reservation("partner", "PT-1", "Khan", "confirmed", "EEE-555", "2026-06-05T10:00:00Z"),
        Reservation("old", "OLD-1", "Hidden", "waiting", "FFF-666", "2026-06-06T10:00:00Z")
    ];

    private static object Reservation(string channelId, string reference, string lastName, string status, string confirmation, string receivedAt) => new
    {
        channelId,
        bookingReference = reference,
        arrival = "2026-07-01",
        departure = "2026-07-03",
        status,
        lastName,
        firstName = "Ada",
        confirmationCode = confirmation,
        bookingId = reference.ToLowerInvariant(),
        receivedAt
    };

    private static IElement? FindWidget(IRenderedComponent<IndexPage> component, string title)
    {
        var heading = component.FindAll(".dashboard-widget h5")
            .SingleOrDefault(item => item.TextContent.Contains(title, StringComparison.Ordinal));
        var card = heading?.ParentElement;
        while (card is not null && !card.ClassList.Contains("dashboard-widget"))
            card = card.ParentElement;
        return card;
    }

    private static IReadOnlyList<IElement> ChannelRows(IElement widget, string channelName)
    {
        var group = widget.QuerySelectorAll(".channel-widget-group")
            .Single(item => item.TextContent.Contains(channelName, StringComparison.Ordinal));
        return group.QuerySelectorAll(".list-group-item").ToList();
    }

    private sealed class ChannelLandingHandler : HttpMessageHandler
    {
        private readonly bool allowed;
        private readonly object[] channels;
        private readonly object[] reservations;
        private readonly object[] bookings;

        public ChannelLandingHandler(bool allowed, object[] channels, object[] reservations, object[] bookings)
        {
            this.allowed = allowed;
            this.channels = channels;
            this.reservations = reservations;
            this.bookings = bookings;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            var method = request.Method;

            if (method == HttpMethod.Get && path.Equals("/api/system/setup/status", StringComparison.OrdinalIgnoreCase))
                return Json(new { requiresSetup = false, reason = "configured" });

            if (method == HttpMethod.Get && path.Equals("/api/system/configuration", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new
                {
                    id = "system",
                    defaultCurrency = "EUR",
                    defaultYear = 2026,
                    channelManagementAllowed = allowed,
                    settings = new Dictionary<string, string>()
                });
            }

            if (method == HttpMethod.Get && path.Equals("/api/channels/status", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new
                {
                    allowed,
                    channels = allowed ? channels : Array.Empty<object>()
                });
            }

            if (method == HttpMethod.Get && path.Equals("/api/channels/reservations", StringComparison.OrdinalIgnoreCase))
            {
                if (!allowed)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
                return Json(reservations);
            }

            if (method == HttpMethod.Get && path.Equals("/api/clients", StringComparison.OrdinalIgnoreCase))
                return Json(new[] { new { id = "client-1", lastName = "Client", firstName = "One" } });

            if (method == HttpMethod.Get && path.StartsWith("/api/bookings", StringComparison.OrdinalIgnoreCase))
                return Json(bookings);

            if (method == HttpMethod.Get && path is "/api/rooms" or "/api/inventory" or "/api/warehouses" or "/api/tariffs" or "/api/assets" or "/api/status")
                return Json(Array.Empty<object>());

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(object payload)
        {
            var json = JsonSerializer.Serialize(payload);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
