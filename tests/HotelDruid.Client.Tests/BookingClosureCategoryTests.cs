using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using ClientDto = HotelDruid.Client.Services.ClientDto;
using RoomDto = HotelDruid.Client.Services.RoomDto;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests;

public class BookingClosureCategoryTests : BunitContext
{
    [Fact]
    public void Maintenance_booking_shows_closure_category_and_keeps_notes()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var bookingApi = new Mock<IBookingApiService>();
        var clientApi = new Mock<IClientApiService>();
        var roomApi = new Mock<IRoomApiService>();
        var year = new Mock<IActiveYearService>();
        var finance = new Mock<IBookingFinanceApiService>();
        var stay = new BookingDto(
            "m-1", today.Year, "client-1", "room-1", today, today.AddDays(2),
            "Maintenance", "Rewire floor", ClosureCategory: "Renovation");

        Services.AddClientLocalizationTestSupport();
        year.SetupGet(x => x.CurrentYear).Returns(today.Year);
        year.Setup(x => x.InitializeAsync()).Returns(Task.CompletedTask);
        year.Setup(x => x.SetActiveYearAsync(It.IsAny<int>(), It.IsAny<bool>())).Returns(Task.CompletedTask);
        bookingApi.Setup(x => x.ListAsync(It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync([stay]);
        bookingApi.Setup(x => x.GetByIdAsync("m-1")).ReturnsAsync(stay);
        clientApi.Setup(x => x.GetAllAsync(It.IsAny<string?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>()))
            .ReturnsAsync([new ClientDto("client-1", "Works", "Crew")]);
        clientApi.Setup(x => x.GetByIdAsync("client-1")).ReturnsAsync(new ClientDto("client-1", "Works", "Crew"));
        roomApi.Setup(x => x.GetRoomsAsync()).ReturnsAsync([new RoomDto("room-1", "Room 1", 2, 1, "A", 1, 0, true)]);
        finance.Setup(x => x.GetSummaryAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new BookingFinanceSummaryDto("m-1", today.Year, 0, 0, 0, 0, 0, 0, 0, 0, "EUR", null, null, 0));
        var deskUser = new Mock<IDeskUserService>();
        deskUser.SetupGet(service => service.Name).Returns("Clerk");

        Services.AddScoped(_ => bookingApi.Object);
        Services.AddScoped(_ => clientApi.Object);
        Services.AddScoped(_ => roomApi.Object);
        Services.AddScoped(_ => year.Object);
        Services.AddScoped(_ => finance.Object);
        Services.AddScoped(_ => deskUser.Object);
        JSInterop.Mode = JSRuntimeMode.Loose;

        var page = Render<Bookings>();
        page.WaitForAssertion(() => page.FindAll(".list-group-item").Should().NotBeEmpty());
        page.FindAll(".list-group-item")[0].Click();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=booking-closure-category]").Should().NotBeNull();
            page.Find("[data-testid=booking-status]").GetAttribute("value").Should().Be("Maintenance");
            page.Markup.Should().Contain("Rewire floor");
            page.Find("[data-testid=booking-closure-category]").GetAttribute("value").Should().Be("Renovation");
        });
    }
}
