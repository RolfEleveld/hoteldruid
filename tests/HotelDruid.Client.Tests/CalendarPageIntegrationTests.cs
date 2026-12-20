using Microsoft.AspNetCore.Components;

// All code before usings removed. Only one namespace and class remain. All test methods are inside CalendarPageIntegrationTests.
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
using CalendarPage = HotelDruid.Client.Pages.Calendar;

namespace HotelDruid.Client.Tests.Integration.Pages;

internal sealed class CalendarPageMockHandler : HttpMessageHandler
{
    private readonly object[] rooms;
    private readonly object[] bookings;
    private readonly object[] clients;

    public List<string> RequestedUris { get; } = new();

    public CalendarPageMockHandler(object[] bookings, object[]? rooms = null, object[]? clients = null)
    {
        this.bookings = bookings;
        this.rooms = rooms ??
        [
            new { id = "room-1", name = "Room 101", capacity = 2, floorNumber = "1", houseNumber = "A" },
            new { id = "room-2", name = "Room 102", capacity = 3, floorNumber = "1", houseNumber = "B" }
        ];
        this.clients = clients ??
        [
            new { id = "client-1", lastName = "Doe", firstName = "Jane" },
            new { id = "client-2", lastName = "Smith", firstName = "Bob" }
        ];
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri;
        var path = uri?.AbsolutePath ?? string.Empty;
        RequestedUris.Add(uri?.PathAndQuery ?? path);

        if (request.Method == HttpMethod.Get && path.Equals("/api/rooms", StringComparison.OrdinalIgnoreCase))
        {
            return JsonResponse(rooms);
        }

        if (request.Method == HttpMethod.Get && path.Equals("/api/clients", StringComparison.OrdinalIgnoreCase))
        {
            return JsonResponse(clients);
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/api/clients/", StringComparison.OrdinalIgnoreCase))
        {
            var id = path["/api/clients/".Length..];
            var match = clients.FirstOrDefault(client =>
            {
                var json = JsonSerializer.SerializeToElement(client);
                return json.TryGetProperty("id", out var value) && string.Equals(value.GetString(), id, StringComparison.OrdinalIgnoreCase);
            });
            return match is null
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
                : JsonResponse(match);
        }

        if (request.Method == HttpMethod.Get && path.Equals("/api/bookings", StringComparison.OrdinalIgnoreCase))
        {
            return JsonResponse(FilterBookings(uri?.Query));
        }

        if (request.Method == HttpMethod.Get && path.Equals("/api/calendar/export/html", StringComparison.OrdinalIgnoreCase))
        {
            var html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\" /></head><body>calendar export</body></html>";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
            response.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment")
            {
                FileName = "calendar-export.html"
            };
            return Task.FromResult(response);
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private object[] FilterBookings(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return bookings;
        }

        DateOnly? from = null;
        DateOnly? to = null;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(parts[0]);
            var value = Uri.UnescapeDataString(parts[1]);
            if (key.Equals("from", StringComparison.OrdinalIgnoreCase) && DateOnly.TryParse(value, out var parsedFrom))
            {
                from = parsedFrom;
            }

            if (key.Equals("to", StringComparison.OrdinalIgnoreCase) && DateOnly.TryParse(value, out var parsedTo))
            {
                to = parsedTo;
            }
        }

        if (!from.HasValue || !to.HasValue)
        {
            return bookings;
        }

        return bookings.Where(booking => BookingOverlaps(booking, from.Value, to.Value)).ToArray();
    }

    private static bool BookingOverlaps(object booking, DateOnly from, DateOnly to)
    {
        var json = JsonSerializer.SerializeToElement(booking);
        if (!json.TryGetProperty("arrivalDate", out var arrivalValue)
            || !DateOnly.TryParse(arrivalValue.GetString(), out var arrival))
        {
            return true;
        }

        var departure = arrival;
        if (json.TryGetProperty("departureDate", out var departureValue)
            && DateOnly.TryParse(departureValue.GetString(), out var parsedDeparture))
        {
            departure = parsedDeparture;
        }

        return arrival <= to && departure >= from;
    }

    private static Task<HttpResponseMessage> JsonResponse(object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }
}

internal static class CalendarPageTestHost
{
    public static CalendarPageMockHandler Register(BunitContext context, object[] bookings, object[]? rooms = null)
        => Register(context, bookings, rooms, new MemoryBrowserStorage());

    public static CalendarPageMockHandler Register(BunitContext context, object[] bookings, object[]? rooms, IBrowserStorage storage)
    {
        context.Services.AddClientLocalizationTestSupport();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var deskUser = new Mock<IDeskUserService>();
        deskUser.SetupGet(x => x.Name).Returns((string?)null);
        context.Services.AddScoped(_ => deskUser.Object);
        context.Services.AddSingleton(storage);
        context.Services.AddScoped<IDeskPreferenceStore, DeskPreferenceStore>();
        var activeYearService = new Mock<IActiveYearService>();
        activeYearService.SetupGet(x => x.CurrentYear).Returns(DateTime.UtcNow.Year);
        activeYearService.Setup(x => x.InitializeAsync()).Returns(Task.CompletedTask);
        activeYearService.Setup(x => x.SetActiveYearAsync(It.IsAny<int>(), It.IsAny<bool>())).Returns(Task.CompletedTask);

        var handler = new CalendarPageMockHandler(bookings, rooms);
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/")
        };

        context.Services.AddSingleton(httpClient);
        context.Services.AddScoped<IBookingApiService, BookingApiService>();
        context.Services.AddScoped<IClientApiService, ClientApiService>();
        context.Services.AddScoped<IRoomApiService, RoomApiService>();
        context.Services.AddScoped<ICalendarHtmlExportApiService, CalendarHtmlExportApiService>();
        context.Services.AddScoped(_ => activeYearService.Object);
        return handler;
    }

    public static object[] CurrentMonthBookings()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var reservedDay = today.Day >= 20 ? 8 : 25;
        var reservedStart = new DateOnly(today.Year, today.Month, reservedDay);
        return
        [
            new { id = "stay-1", year = today.Year, clientId = "client-1", roomId = "room-1", arrivalDate = today.AddDays(-1).ToString("yyyy-MM-dd"), departureDate = today.AddDays(2).ToString("yyyy-MM-dd"), actualArrivalDate = today.AddDays(-1).ToString("yyyy-MM-dd"), actualGuestCount = 2, status = "Confirmed" },
            new { id = "res-1", year = today.Year, clientId = "client-2", roomId = "room-2", arrivalDate = today.ToString("yyyy-MM-dd"), departureDate = today.AddDays(3).ToString("yyyy-MM-dd"), status = "Confirmed" },
            new { id = "res-2", year = today.Year, clientId = "client-1", roomId = "room-1", arrivalDate = reservedStart.ToString("yyyy-MM-dd"), departureDate = reservedStart.AddDays(3).ToString("yyyy-MM-dd"), status = "Confirmed" }
        ];
    }
}

public class CalendarPageIntegrationTests : BunitContext
{
    private readonly CalendarPageMockHandler handler;

    public CalendarPageIntegrationTests()
    {
        handler = CalendarPageTestHost.Register(this, CalendarPageTestHost.CurrentMonthBookings());
    }

    [Fact]
    public void CalendarPage_ShouldRenderMonthListAndColorCodedOccupancy()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var expectedDayCount = DateTime.DaysInMonth(today.Year, today.Month);
        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-month-item").Should().HaveCount(12);
            component.Find(".calendar-month-picker").GetAttribute("value").Should().Be(today.ToString("yyyy-MM"));
            component.FindAll(".calendar-day-header").Should().HaveCount(expectedDayCount);
            component.Markup.Should().Contain("calendar-table");
            component.FindAll(".calendar-day-header .day-name").Should().BeEmpty();
            component.FindAll(".calendar-day-cell.is-occupied").Should().NotBeEmpty();
            component.FindAll(".calendar-day-cell.is-reserved").Should().NotBeEmpty();
        });

        component.Markup.Should().Contain("Months");
        component.Markup.Should().Contain("Buildings");
        component.Markup.Should().Contain("Day Details");
        component.Markup.Should().Contain("Room 101");
        component.Markup.Should().NotContain("Room 102");
        component.FindAll(".calendar-room-cell").Should().Contain(cell => cell.TextContent.Contains("Room 101", StringComparison.OrdinalIgnoreCase));
        component.FindAll(".calendar-room-cell").Should().NotContain(cell => cell.TextContent.Contains("Room 102", StringComparison.OrdinalIgnoreCase));
        component.Find("#calendar-building-A").HasAttribute("checked").Should().BeTrue();
        component.Find("#calendar-building-B").HasAttribute("checked").Should().BeFalse();

        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var saturday = Enumerable.Range(0, expectedDayCount)
            .Select(offset => monthStart.AddDays(offset))
            .FirstOrDefault(day => day.DayOfWeek == DayOfWeek.Saturday);
        var sunday = Enumerable.Range(0, expectedDayCount)
            .Select(offset => monthStart.AddDays(offset))
            .FirstOrDefault(day => day.DayOfWeek == DayOfWeek.Sunday);

        if (saturday != default)
        {
            component.FindAll(".calendar-day-header")
                .Single(cell => cell.TextContent.Trim() == saturday.Day.ToString())
                .ClassList.Should().Contain("is-weekend-saturday");
        }

        if (sunday != default)
        {
            component.FindAll(".calendar-day-header")
                .Single(cell => cell.TextContent.Trim() == sunday.Day.ToString())
                .ClassList.Should().Contain("is-weekend-sunday");
        }
    }

    [Fact]
    public void CalendarPage_ShouldFetchOnlyTheVisibleMonthWindow()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = new DateOnly(today.Year, today.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Should().NotBeEmpty();
        });

        handler.RequestedUris.Should().Contain(uri =>
            uri.StartsWith("/api/bookings?", StringComparison.OrdinalIgnoreCase)
            && uri.Contains($"from={from:yyyy-MM-dd}", StringComparison.Ordinal)
            && uri.Contains($"to={to:yyyy-MM-dd}", StringComparison.Ordinal));
        handler.RequestedUris.Should().Contain(uri =>
            uri.StartsWith("/api/clients?", StringComparison.OrdinalIgnoreCase)
            && uri.Contains($"from={from:yyyy-MM-dd}", StringComparison.Ordinal)
            && uri.Contains($"to={to:yyyy-MM-dd}", StringComparison.Ordinal));
        handler.RequestedUris.Should().NotContain(uri =>
            uri.StartsWith("/api/bookings?year=", StringComparison.OrdinalIgnoreCase)
            || uri.Equals("/api/bookings", StringComparison.OrdinalIgnoreCase)
            || uri.Equals("/api/clients", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CalendarPage_ShouldShowSelectedRoomDetails_WhenRoomNumberIsClicked()
    {
        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-day-cell.is-occupied").Should().NotBeEmpty();
        });

        component.FindAll(".calendar-room-cell")
            .Single(cell => cell.TextContent.Trim() == "Room 101")
            .Click();

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("Room Details");
            component.Markup.Should().Contain("Room 101");
            component.FindAll(".calendar-detail-room-entry").Should().HaveCount(2);
            component.Markup.Should().Contain("Doe, Jane");
            component.Markup.Should().Contain("Stay");
        });
    }

    [Fact]
    public void CalendarPage_ShouldShowSelectedDayDetails_WhenDayHeaderIsClicked()
    {
        var component = Render<CalendarPage>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Should().NotBeEmpty();
        });

        component.FindAll(".calendar-day-header")
            .Single(cell => cell.TextContent.Trim() == today.Day.ToString())
            .Click();

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("Day Details");
            component.Markup.Should().Contain(today.ToString("dddd, dd MMMM yyyy"));
            component.FindAll(".calendar-detail-day-entry").Should().HaveCount(1);
            component.Markup.Should().Contain("Room 101");
            component.Markup.Should().NotContain("Room 102");
        });
    }

    [Fact]
    public void CalendarPage_ShouldShowReservationRecord_WhenOccupiedCellIsClicked()
    {
        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-day-cell.is-occupied").Should().NotBeEmpty();
        });

        component.FindAll(".calendar-day-cell.is-occupied").First().Click();

        // Occupied cells jump straight to the reservation editor, same target as "Open reservation".
        var navigation = Services.GetRequiredService<NavigationManager>();
        component.WaitForAssertion(() =>
        {
            navigation.Uri.Should().Contain("/bookings?selectedId=stay-1");
            navigation.Uri.Should().Contain("edit=true");
        });
    }

    [Fact]
    public void CalendarPage_ShouldShowRoomsFromEverySelectedBuilding()
    {
        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Should().ContainSingle(cell => cell.TextContent.Contains("Room 101"));
        });

        component.Find("#calendar-building-B").Change(true);

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Select(cell => cell.TextContent.Trim())
                .Should().ContainInOrder("Room 101", "Room 102");
            component.Find("#calendar-building-A").HasAttribute("checked").Should().BeTrue();
            component.Find("#calendar-building-B").HasAttribute("checked").Should().BeTrue();
        });

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        component.FindAll(".calendar-day-header")
            .Single(cell => cell.TextContent.Trim() == today.Day.ToString())
            .Click();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-detail-day-entry").Should().HaveCount(2);
            component.Markup.Should().Contain("Room 101");
            component.Markup.Should().Contain("Room 102");
        });
    }

    [Theory]
    [InlineData(2025, 12)]
    [InlineData(2026, 1)]
    public void CalendarPage_ShouldShowCorrectMonth_WhenYearMonthRouteParametersProvided(int year, int month)
    {
        var component = Render<CalendarPage>(parameters =>
        {
            parameters.Add(p => p.year, year);
            parameters.Add(p => p.month, month);
        });

        component.WaitForAssertion(() =>
        {
            var expected = new DateOnly(year, month, 1).ToString("MMMM yyyy");
            component.Markup.Should().Contain(expected);
            component.Find(".calendar-month-picker").GetAttribute("value").Should().Be($"{year:D4}-{month:D2}");
            component.FindAll(".calendar-day-header").Should().HaveCount(DateTime.DaysInMonth(year, month));
        });

        var from = new DateOnly(year, month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        handler.RequestedUris.Should().Contain(uri =>
            uri.Contains($"from={from:yyyy-MM-dd}", StringComparison.Ordinal)
            && uri.Contains($"to={to:yyyy-MM-dd}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2024, 7)]
    [InlineData(2027, 3)]
    public void CalendarPage_ShouldShowCorrectMonth_WhenYearMonthQueryParametersProvided(int year, int month)
    {
        var uri = $"/calendar?year={year}&month={month}";
        var navMan = Services.GetRequiredService<NavigationManager>() as Bunit.TestDoubles.BunitNavigationManager;
        navMan?.NavigateTo(uri);

        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            var expected = new DateOnly(year, month, 1).ToString("MMMM yyyy");
            component.Markup.Should().Contain(expected);
            component.FindAll(".calendar-day-header").Should().HaveCount(DateTime.DaysInMonth(year, month));
        });
    }
}

public class CalendarPageBuildingFilterTests : BunitContext
{
    [Fact]
    public void CalendarPage_ShouldSelectTheOnlyBuilding_WhenHotelHasOneBuilding()
    {
        CalendarPageTestHost.Register(
            this,
            [
                new { id = "stay-a", year = 2026, clientId = "client-1", roomId = "room-1", arrivalDate = "2026-06-10", departureDate = "2026-06-12", actualArrivalDate = "2026-06-10", status = "Confirmed" }
            ],
            [
                new { id = "room-1", name = "Room 101", capacity = 2, floorNumber = "1", houseNumber = "A" },
                new { id = "room-2", name = "Room 102", capacity = 2, floorNumber = "1", houseNumber = "A" }
            ]);

        var component = Render<CalendarPage>(parameters =>
        {
            parameters.Add(p => p.year, 2026);
            parameters.Add(p => p.month, 6);
        });

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-building-option").Should().HaveCount(1);
            component.Find("#calendar-building-A").HasAttribute("checked").Should().BeTrue();
            component.FindAll(".calendar-room-cell").Select(cell => cell.TextContent.Trim())
                .Should().ContainInOrder("Room 101", "Room 102");
        });
    }

    [Fact]
    public void CalendarPage_ShouldTreatRoomsWithoutAHouseAsTheDefaultBuilding()
    {
        CalendarPageTestHost.Register(
            this,
            [
                new { id = "stay-default", year = 2026, clientId = "client-1", roomId = "room-open", arrivalDate = "2026-06-10", departureDate = "2026-06-12", actualArrivalDate = "2026-06-10", status = "Confirmed" }
            ],
            [
                new { id = "room-a", name = "Room 101", capacity = 2, floorNumber = "1", houseNumber = "A" },
                new { id = "room-open", name = "Room 9", capacity = 2, floorNumber = "1", houseNumber = "" }
            ]);

        var component = Render<CalendarPage>(parameters =>
        {
            parameters.Add(p => p.year, 2026);
            parameters.Add(p => p.month, 6);
        });

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-building-option").Should().HaveCount(2);
            component.Find("#calendar-building-A").HasAttribute("checked").Should().BeTrue();
            component.Find("#calendar-building-default").HasAttribute("checked").Should().BeFalse();
            component.Markup.Should().Contain("Default building");
            component.FindAll(".calendar-room-cell").Should().ContainSingle(cell => cell.TextContent.Contains("Room 101"));
            component.Markup.Should().NotContain("Room 9");
        });

        component.Find("#calendar-building-default").Change(true);

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Select(cell => cell.TextContent.Trim())
                .Should().Contain(new[] { "Room 101", "Room 9" });
        });
    }

    [Fact]
    public void CalendarPage_ShouldHideStaysOutsideTheSelectedMonth()
    {
        var handler = CalendarPageTestHost.Register(
            this,
            [
                new { id = "march-stay", year = 2026, clientId = "client-1", roomId = "room-1", arrivalDate = "2026-03-10", departureDate = "2026-03-12", actualArrivalDate = "2026-03-10", status = "Confirmed" },
                new { id = "july-stay", year = 2026, clientId = "client-2", roomId = "room-1", arrivalDate = "2026-07-10", departureDate = "2026-07-12", actualArrivalDate = "2026-07-10", status = "Confirmed" }
            ],
            [
                new { id = "room-1", name = "Room 101", capacity = 2, floorNumber = "1", houseNumber = "A" }
            ]);

        var component = Render<CalendarPage>(parameters =>
        {
            parameters.Add(p => p.year, 2026);
            parameters.Add(p => p.month, 3);
        });

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("March 2026");
            component.FindAll(".calendar-day-header").Should().HaveCount(31);
            component.FindAll(".calendar-day-cell.is-occupied").Should().NotBeEmpty();
        });

        handler.RequestedUris.Should().Contain(uri =>
            uri.Contains("from=2026-03-01", StringComparison.Ordinal)
            && uri.Contains("to=2026-03-31", StringComparison.Ordinal));

        component.FindAll(".calendar-day-header")
            .Single(cell => cell.TextContent.Trim() == "10")
            .Click();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-detail-day-entry").Should().HaveCount(1);
            component.Markup.Should().Contain("Doe, Jane");
        });
    }
}

internal sealed class MemoryBrowserStorage : IBrowserStorage
{
    public Dictionary<string, string> Local { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Session { get; } = new(StringComparer.Ordinal);

    public Task<string?> GetLocalAsync(string key)
        => Task.FromResult(Local.TryGetValue(key, out var value) ? value : null);

    public Task SetLocalAsync(string key, string value)
    {
        Local[key] = value;
        return Task.CompletedTask;
    }

    public Task<string?> GetSessionAsync(string key)
        => Task.FromResult(Session.TryGetValue(key, out var value) ? value : null);

    public Task SetSessionAsync(string key, string value)
    {
        Session[key] = value;
        return Task.CompletedTask;
    }
}

public class CalendarPagePreferenceTests : BunitContext
{
    private static readonly object[] TwoBuildingRooms =
    [
        new { id = "room-1", name = "Room 101", capacity = 2, floorNumber = "1", houseNumber = "A" },
        new { id = "room-2", name = "Room 102", capacity = 3, floorNumber = "1", houseNumber = "B" }
    ];

    [Fact]
    public void CalendarPage_ShouldUseProfileDefaultBuilding_OnAFreshSession()
    {
        var storage = new MemoryBrowserStorage();
        storage.Local["hoteldruid.profile"] = """{"defaultBuilding":"B"}""";
        CalendarPageTestHost.Register(this, CalendarPageTestHost.CurrentMonthBookings(), TwoBuildingRooms, storage);

        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Should().ContainSingle(cell => cell.TextContent.Contains("Room 102"));
            component.Markup.Should().NotContain("Room 101");
            component.Find("#calendar-building-B").HasAttribute("checked").Should().BeTrue();
            component.Find("#calendar-building-A").HasAttribute("checked").Should().BeFalse();
            component.FindAll(".calendar-reset-profile").Should().BeEmpty();
        });
    }

    [Fact]
    public void CalendarPage_ShouldRestoreBuildingsAndMonth_FromSessionStorage()
    {
        var storage = new MemoryBrowserStorage();
        storage.Session["hoteldruid.calendar.session"] = """{"year":2026,"month":3,"buildings":["A","B"]}""";
        CalendarPageTestHost.Register(this, CalendarPageTestHost.CurrentMonthBookings(), TwoBuildingRooms, storage);

        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("March 2026");
            component.Find(".calendar-month-picker").GetAttribute("value").Should().Be("2026-03");
            component.FindAll(".calendar-day-header").Should().HaveCount(31);
            component.FindAll(".calendar-room-cell").Select(cell => cell.TextContent.Trim())
                .Should().ContainInOrder("Room 101", "Room 102");
        });
    }

    [Fact]
    public void CalendarPage_ShouldLetExplicitRouteMonthOverrideSessionMonth()
    {
        var storage = new MemoryBrowserStorage();
        storage.Session["hoteldruid.calendar.session"] = """{"year":2026,"month":3,"buildings":["A"]}""";
        CalendarPageTestHost.Register(this, CalendarPageTestHost.CurrentMonthBookings(), TwoBuildingRooms, storage);

        var component = Render<CalendarPage>(parameters =>
        {
            parameters.Add(p => p.year, 2026);
            parameters.Add(p => p.month, 7);
        });

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("July 2026");
            component.FindAll(".calendar-day-header").Should().HaveCount(31);
            storage.Session["hoteldruid.calendar.session"].Should().Contain("\"month\":7");
        });
    }

    [Fact]
    public void CalendarPage_ShouldLetQueryMonthOverrideSessionMonth()
    {
        var storage = new MemoryBrowserStorage();
        storage.Session["hoteldruid.calendar.session"] = """{"year":2026,"month":3,"buildings":["A"]}""";
        CalendarPageTestHost.Register(this, CalendarPageTestHost.CurrentMonthBookings(), TwoBuildingRooms, storage);

        var navMan = Services.GetRequiredService<NavigationManager>() as Bunit.TestDoubles.BunitNavigationManager;
        navMan?.NavigateTo("/calendar?year=2026&month=8");

        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("August 2026");
            component.FindAll(".calendar-day-header").Should().HaveCount(31);
            storage.Session["hoteldruid.calendar.session"].Should().Contain("\"month\":8");
        });
    }

    [Fact]
    public void CalendarPage_ShouldResetBuildingsToTheProfileDefault()
    {
        var storage = new MemoryBrowserStorage();
        storage.Local["hoteldruid.profile"] = """{"defaultBuilding":"A"}""";
        CalendarPageTestHost.Register(this, CalendarPageTestHost.CurrentMonthBookings(), TwoBuildingRooms, storage);

        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Should().ContainSingle(cell => cell.TextContent.Contains("Room 101"));
        });

        component.Find("#calendar-building-B").Change(true);

        component.WaitForAssertion(() =>
        {
            component.Find(".calendar-reset-profile").Should().NotBeNull();
            component.FindAll(".calendar-room-cell").Should().HaveCount(2);
        });

        component.Find(".calendar-reset-profile").Click();

        component.WaitForAssertion(() =>
        {
            component.FindAll(".calendar-room-cell").Should().ContainSingle(cell => cell.TextContent.Contains("Room 101"));
            component.Markup.Should().NotContain("Room 102");
            component.FindAll(".calendar-reset-profile").Should().BeEmpty();
            storage.Session["hoteldruid.calendar.session"].Should().Contain("\"A\"");
        });
    }

    [Fact]
    public void CalendarPage_ShouldExportHtmlForTheSelectedMonthAndBuildings()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var component = Render<CalendarPage>();

        component.WaitForAssertion(() =>
        {
            component.Find(".calendar-export-html").Should().NotBeNull();
            component.FindAll(".calendar-room-cell").Should().NotBeEmpty();
        });

        component.Find(".calendar-export-html").Click();

        component.WaitForAssertion(() =>
        {
            handler.RequestedUris.Should().Contain(uri =>
                uri.StartsWith("/api/calendar/export/html?", StringComparison.OrdinalIgnoreCase)
                && uri.Contains($"year={today.Year}", StringComparison.Ordinal)
                && uri.Contains($"month={today.Month}", StringComparison.Ordinal)
                && uri.Contains("buildings=A", StringComparison.Ordinal)
                && uri.Contains("lang=en", StringComparison.Ordinal));
            component.FindAll(".calendar-export-error").Should().BeEmpty();
        });
    }
}
