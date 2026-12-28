using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using ClientRoomDto = HotelDruid.Client.Services.RoomDto;
using ArrivalPage = HotelDruid.Client.Pages.Arrival;

namespace HotelDruid.Client.Tests.Integration.Pages;

public class BookingLifecycleClickTests : BunitContext
{
    private readonly Mock<IBookingApiService> bookingApi = new();
    private readonly Mock<IClientApiService> clientApi = new();
    private readonly Mock<IRoomApiService> roomApi = new();
    private readonly Mock<IActiveYearService> activeYearService = new();
    private readonly Mock<IBookingFinanceApiService> financeApi = new();
    private readonly Mock<ITariffApiService> tariffApi = new();
    private readonly Mock<IDeskUserService> deskUser = new();
    private readonly List<BookingDto> bookings;
    private readonly DateOnly today = DateOnly.FromDateTime(DateTime.Today);

    public BookingLifecycleClickTests()
    {
        bookings =
        [
            new("arr-1", today.Year, "client-2", "room-2", today, today.AddDays(2), "Confirmed", "Arrival expected", ExpectedGuestCount: 2, TariffTotalPrice: 80),
            new("stay-1", today.Year, "client-1", "room-1", today.AddDays(-1), today.AddDays(2), "CheckedIn", "In house", today.AddDays(-1), 2, ExpectedGuestCount: 2, TariffTotalPrice: 90)
        ];

        Services.AddClientLocalizationTestSupport();
        activeYearService.SetupGet(x => x.CurrentYear).Returns(today.Year);
        activeYearService.Setup(x => x.InitializeAsync()).Returns(Task.CompletedTask);
        activeYearService.Setup(x => x.SetActiveYearAsync(It.IsAny<int>(), It.IsAny<bool>())).Returns(Task.CompletedTask);

        bookingApi.Setup(x => x.ListAsync(It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(() => bookings.ToList());
        bookingApi.Setup(x => x.ListArrivalsAsync(It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(() => bookings.Where(booking => booking.ActualArrivalDate is null && booking.Status != "NoShow").ToList());
        bookingApi.Setup(x => x.ListStaysAsync(It.IsAny<int?>()))
            .ReturnsAsync(() => bookings.Where(booking => booking.ActualArrivalDate is not null && booking.ActualDepartureDate is null && booking.Status != "CheckedOut").ToList());
        bookingApi.Setup(x => x.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => bookings.FirstOrDefault(booking => booking.Id == id));
        bookingApi.Setup(x => x.GetAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((int year, string id) => bookings.FirstOrDefault(booking => booking.Id == id && booking.Year == year));
        bookingApi.Setup(x => x.CheckOutAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<BookingCheckOutRequest>()))
            .ReturnsAsync((int year, string id, BookingCheckOutRequest request) =>
            {
                var current = bookings.First(booking => booking.Id == id);
                var updated = current with { Status = "CheckedOut", ActualDepartureDate = request.ActualDepartureDate };
                bookings[bookings.FindIndex(booking => booking.Id == id)] = updated;
                return updated;
            });
        bookingApi.Setup(x => x.MarkNoShowAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<BookingNoShowRequest>()))
            .ReturnsAsync((int year, string id, BookingNoShowRequest request) =>
            {
                var current = bookings.First(booking => booking.Id == id);
                var updated = current with { Status = "NoShow", Notes = request.Notes };
                bookings[bookings.FindIndex(booking => booking.Id == id)] = updated;
                return updated;
            });
        bookingApi.Setup(x => x.CheckInAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<BookingCheckInRequest>()))
            .ReturnsAsync((int year, string id, BookingCheckInRequest request) =>
            {
                var current = bookings.First(booking => booking.Id == id);
                var updated = current with
                {
                    Status = "CheckedIn",
                    ActualArrivalDate = request.ActualArrivalDate,
                    ActualGuestCount = request.ActualGuestCount
                };
                bookings[bookings.FindIndex(booking => booking.Id == id)] = updated;
                return updated;
            });

        clientApi.Setup(x => x.GetAllAsync(It.IsAny<string?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>()))
            .ReturnsAsync(new List<HotelDruid.Client.Services.ClientDto>
            {
                new("client-1", "Adams", "Anna"),
                new("client-2", "Brown", "Ben")
            });
        clientApi.Setup(x => x.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => id == "client-2"
                ? new HotelDruid.Client.Services.ClientDto("client-2", "Brown", "Ben")
                : new HotelDruid.Client.Services.ClientDto("client-1", "Adams", "Anna"));
        roomApi.Setup(x => x.GetRoomsAsync()).ReturnsAsync(new List<ClientRoomDto>
        {
            new("room-1", "Room 1", 2, 1, "A", 1, 0, true),
            new("room-2", "Room 2", 2, 1, "A", 2, 0, true)
        });
        financeApi.Setup(x => x.GetSummaryAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((int year, string bookingId) => new BookingFinanceSummaryDto(
                bookingId, year, 80m, 0m, 80m, 0m, 0m, 0m, 0m, 80m, "EUR", null, null, 1));
        financeApi.Setup(x => x.ListTransactionsAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new List<BookingTransactionDto>());
        tariffApi.Setup(x => x.ResolveTariffAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<int>()))
            .ReturnsAsync(new TariffResolutionDto("tariff-1", "Rack", 2, 40, 40, 80, null, "always"));
        deskUser.SetupGet(service => service.Name).Returns("Claire Pettite");

        Services.AddScoped(_ => bookingApi.Object);
        Services.AddScoped(_ => clientApi.Object);
        Services.AddScoped(_ => roomApi.Object);
        Services.AddScoped(_ => activeYearService.Object);
        Services.AddScoped(_ => financeApi.Object);
        Services.AddScoped(_ => tariffApi.Object);
        Services.AddScoped(_ => deskUser.Object);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void BookingsPage_ClickArrived_OpensTheCheckInPage()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/bookings?view=arrivals");
        var component = Render<Bookings>();

        component.WaitForAssertion(() => component.FindAll(".list-group-item").Should().NotBeEmpty());
        component.FindAll(".list-group-item")[0].Click();
        component.WaitForAssertion(() => component.Markup.Should().Contain("Arrived"));

        component.FindAll("button").First(button => button.TextContent.Contains("Arrived")).Click();

        navigation.Uri.Should().Contain($"/arrival/{today.Year}/arr-1");
    }

    [Fact]
    public void BookingsPage_ClickCheckOut_PostsCheckoutAndClosesTheEditor()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/bookings?view=stays");
        var component = Render<Bookings>();

        component.WaitForAssertion(() => component.FindAll(".list-group-item").Should().ContainSingle());
        component.Find(".list-group-item").Click();
        component.WaitForAssertion(() => component.Markup.Should().Contain("Check Out"));

        component.FindAll("button").First(button => button.TextContent.Contains("Check Out")).Click();

        component.WaitForAssertion(() =>
        {
            bookingApi.Verify(x => x.CheckOutAsync(
                today.Year,
                "stay-1",
                It.Is<BookingCheckOutRequest>(request => request.Status == "CheckedOut")), Times.Once);
            component.Markup.Should().Contain("Select a booking from the list or create a new one");
            component.Markup.Should().NotContain("Check Out");
        });
    }

    [Fact]
    public void BookingsPage_ClickNoShow_PostsNoShowAndClosesTheEditor()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/bookings?view=arrivals");
        var component = Render<Bookings>();

        component.WaitForAssertion(() => component.FindAll(".list-group-item").Should().NotBeEmpty());
        component.FindAll(".list-group-item")[0].Click();
        component.WaitForAssertion(() => component.Markup.Should().Contain("Mark No-Show"));

        component.FindAll("button").First(button => button.TextContent.Contains("Mark No-Show")).Click();

        component.WaitForAssertion(() =>
        {
            bookingApi.Verify(x => x.MarkNoShowAsync(
                today.Year,
                "arr-1",
                It.Is<BookingNoShowRequest>(request => request.Status == "NoShow" && request.Notes == "Arrival expected")), Times.Once);
            component.Markup.Should().Contain("Select a booking from the list or create a new one");
            component.FindAll(".list-group-item").Should().BeEmpty();
        });
    }

    [Fact]
    public void ArrivalPage_ClickMarkArrived_ChecksTheGuestIn()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/arrival/{today.Year}/arr-1");
        var component = Render<ArrivalPage>(parameters => parameters
            .Add(page => page.Year, today.Year)
            .Add(page => page.Id, "arr-1"));

        component.WaitForAssertion(() => component.Markup.Should().Contain("Mark arrived"));
        component.FindAll("button").First(button => button.TextContent.Contains("Mark arrived")).Click();

        component.WaitForAssertion(() =>
        {
            bookingApi.Verify(x => x.CheckInAsync(
                today.Year,
                "arr-1",
                It.Is<BookingCheckInRequest>(request => request.ActualGuestCount == 2 && request.Status == "CheckedIn")), Times.Once);
            component.Markup.Should().Contain("Guest marked arrived.");
            component.Markup.Should().Contain("CheckedIn");
            component.FindAll("button").Should().NotContain(button => button.TextContent.Contains("Mark arrived"));
        });
    }
}
