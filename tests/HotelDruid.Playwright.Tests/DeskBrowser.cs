using System.Globalization;
using Microsoft.Playwright;

namespace HotelDruid.Playwright.Tests;

public sealed class DeskBrowser
{
    private readonly DeskFixture _desk;

    public DeskBrowser(DeskFixture desk, IPage page)
    {
        _desk = desk;
        Page = page;
        Page.SetDefaultTimeout(60_000);
    }

    public IPage Page { get; }

    public async Task OpenAsync(string path)
    {
        var url = _desk.BaseUrl.TrimEnd('/') + path;
        await Page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 120_000 });
        await Page.Locator(".landing-hero, .bookings-manager, .container-fluid, h5, h1").First.WaitForAsync();
    }

    public async Task SetClerkAsync(string name)
    {
        await OpenAsync("/profile");
        await Page.GetByTestId("desk-header-name").WaitForAsync();
        var input = Page.GetByTestId("profile-desk-name");
        if (await input.CountAsync() > 0 && await input.IsVisibleAsync())
        {
            await input.FillAsync(name);
            await Page.GetByTestId("profile-save").ClickAsync();
        }
        else
        {
            // An open desk still answers /api/me, and Profile then hides the name field.
            // The desk keeps the clerk label in browser storage under hoteldruid.deskUser.
            await Page.EvaluateAsync(
                "clerk => localStorage.setItem('hoteldruid.deskUser', clerk)",
                name);
            await Page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        }

        await Assertions.Expect(Page.GetByTestId("desk-header-name")).ToContainTextAsync(name);
    }

    public async Task SetCityTaxPerRoomNightAsync(decimal amount)
    {
        await OpenAsync("/taxes");
        await Page.GetByTestId("taxes-city-basis").SelectOptionAsync("RoomNight");
        await Page.GetByTestId("taxes-city-amount").FillAsync(amount.ToString("0.00", CultureInfo.InvariantCulture));
        await Page.GetByTestId("taxes-save").ClickAsync();
        await Page.GetByTestId("taxes-message").WaitForAsync();
    }

    public async Task<BookingResponse> CreateReservationAsync(StayScenario stay, DateOnly arrival, DateOnly departure, int guests = 2)
    {
        await OpenAsync("/bookings/new");
        await Page.GetByTestId("booking-arrival").WaitForAsync();
        await Page.GetByTestId("booking-arrival").FillAsync(arrival.ToString("yyyy-MM-dd"));
        await Page.GetByTestId("booking-departure").FillAsync(departure.ToString("yyyy-MM-dd"));
        await Page.GetByTestId("booking-expected-guests").FillAsync(guests.ToString(CultureInfo.InvariantCulture));

        await TypeSearchAsync("booking-room-search", stay.RoomName);
        var roomMatch = Page.GetByTestId("booking-room-match").Filter(new LocatorFilterOptions { HasText = stay.RoomName });
        await roomMatch.First.ClickAsync();
        await Page.GetByTestId("booking-selected-room").WaitForAsync();

        var preview = Page.GetByTestId("booking-tariff-preview");
        await preview.WaitForAsync();
        var nights = departure.DayNumber - arrival.DayNumber;
        var expected = (stay.PricePerNight * nights).ToString("0.00", CultureInfo.InvariantCulture);
        await Assertions.Expect(preview).ToContainTextAsync(expected);

        await TypeSearchAsync("booking-client-search", stay.LastName);
        var clientMatch = Page.GetByTestId("booking-client-match").Filter(new LocatorFilterOptions { HasText = stay.LastName });
        await clientMatch.First.ClickAsync();
        await Page.GetByTestId("booking-selected-client").WaitForAsync();

        await Page.GetByTestId("booking-save").ClickAsync();
        var error = Page.GetByTestId("booking-error");
        var listed = Page.GetByTestId("booking-list-item").Filter(new LocatorFilterOptions { HasText = stay.LastName });
        await listed.Or(error).First.WaitForAsync();
        if (await error.CountAsync() > 0 && await error.IsVisibleAsync())
            throw new InvalidOperationException("Saving the reservation failed: " + await error.InnerTextAsync());

        return await _desk.Api.FindBookingByClientAsync(stay.ClientId);
    }

    public async Task OpenBookingAsync(BookingResponse booking)
    {
        var from = booking.ArrivalDate ?? DateOnly.FromDateTime(DateTime.Today);
        var to = booking.DepartureDate ?? from.AddDays(2);
        await OpenAsync($"/bookings?selectedId={Uri.EscapeDataString(booking.Id!)}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&edit=true");
        await Page.GetByTestId("booking-status").WaitForAsync();
    }

    public async Task OpenFinanceAsync(BookingResponse booking)
    {
        await OpenAsync($"/booking-finance?selectedId={Uri.EscapeDataString(booking.Id!)}&year={booking.Year}");
        await Page.GetByTestId("finance-stay-total").WaitForAsync();
    }

    public async Task AddBookingCostAsync(BookingResponse booking, string description, decimal amount)
    {
        await OpenAsync($"/booking-costs?year={booking.Year}&bookingId={Uri.EscapeDataString(booking.Id!)}&new=true");
        await Page.GetByTestId("booking-cost-amount").WaitForAsync();
        await Page.GetByTestId("booking-cost-amount").FillAsync(amount.ToString("0.00", CultureInfo.InvariantCulture));
        await Page.GetByTestId("booking-cost-description").FillAsync(description);
        await Page.GetByTestId("booking-cost-save").ClickAsync();
        await Page.GetByTestId("booking-cost-item").Filter(new LocatorFilterOptions { HasText = description }).First.WaitForAsync();
    }

    public async Task TakeDepositAsync(decimal amount)
    {
        var money = Page.GetByTestId("take-money").First;
        await money.WaitForAsync();
        await FillAmountAsync(money.GetByTestId("take-money-amount"), amount);
        await money.GetByTestId("take-money-deposit").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("finance-deposits")).ToContainTextAsync(amount.ToString("0.00", CultureInfo.InvariantCulture));
    }

    public async Task TakePaymentAsync(decimal amount)
    {
        var money = Page.GetByTestId("take-money").First;
        await money.WaitForAsync();
        await FillAmountAsync(money.GetByTestId("take-money-amount"), amount);
        await money.GetByTestId("take-money-payment").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("finance-payments")).ToContainTextAsync(amount.ToString("0.00", CultureInfo.InvariantCulture));
    }

    public async Task CheckInAsync(BookingResponse booking)
    {
        await OpenBookingAsync(booking);
        await Page.GetByTestId("booking-check-in").ClickAsync();
        await Page.GetByTestId("arrival-mark-arrived").ClickAsync();
        await Page.GetByTestId("arrival-saved").WaitForAsync();
        await Assertions.Expect(Page.GetByTestId("arrival-status")).ToContainTextAsync("CheckedIn");
    }

    public async Task CheckOutAsync(BookingResponse booking)
    {
        await OpenBookingAsync(booking);
        await Page.GetByTestId("booking-check-out").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("booking-check-out")).ToHaveCountAsync(0);
    }

    public async Task OpenLedgerAsync(BookingResponse booking)
    {
        await OpenAsync($"/ledger?bookingId={Uri.EscapeDataString(booking.Id!)}");
        await Page.GetByTestId("ledger-table").WaitForAsync();
    }

    public static decimal ParseMoney(string text)
    {
        var token = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        return decimal.Parse(token, CultureInfo.InvariantCulture);
    }

    private async Task TypeSearchAsync(string testId, string value)
    {
        var input = Page.GetByTestId(testId);
        await input.ClickAsync();
        await input.FillAsync("");
        await input.PressSequentiallyAsync(value);
    }

    private static async Task FillAmountAsync(ILocator input, decimal amount)
    {
        await input.ClickAsync();
        await input.FillAsync("");
        await input.PressSequentiallyAsync(amount.ToString("0.00", CultureInfo.InvariantCulture));
        await input.BlurAsync();
    }
}
