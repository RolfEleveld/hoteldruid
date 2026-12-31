using Microsoft.Playwright;

namespace HotelDruid.Playwright.Tests;

/// <summary>
/// Browser tests for the booking finance desk. Each fact seeds its own room,
/// tariff, and guest, then drives the Blazor screens.
/// </summary>
[Collection("desk")]
public sealed class BookingFinanceE2ETests
{
    private readonly DeskFixture _desk;

    public BookingFinanceE2ETests(DeskFixture desk) => _desk = desk;

    [Fact]
    public async Task CreateReservation_WithTariff_ShowsPricedTotal()
    {
        await RunAsync(nameof(CreateReservation_WithTariff_ShowsPricedTotal), async page =>
        {
            var stay = await SeedAsync();
            var arrival = Today();
            var departure = arrival.AddDays(2);
            var desk = new DeskBrowser(_desk, page);

            var booking = await desk.CreateReservationAsync(stay, arrival, departure);
            Assert.Equal(stay.TariffId, booking.TariffId);
            Assert.Equal(200d, booking.TariffTotalPrice);

            await desk.OpenFinanceAsync(booking);
            await Assertions.Expect(page.GetByTestId("finance-stay-total")).ToContainTextAsync("200.00");

            var finance = await _desk.Api.GetFinanceAsync(booking.Year, booking.Id!);
            Assert.Equal(200m, finance.StayTotal);
            Assert.Equal(stay.TariffId, finance.TariffId);
        });
    }

    [Fact]
    public async Task ExtraCharges_BreakfastParkingAndCityTax_UpdateFolio()
    {
        await RunAsync(nameof(ExtraCharges_BreakfastParkingAndCityTax_UpdateFolio), async page =>
        {
            var stay = await SeedAsync();
            var arrival = Today();
            var departure = arrival.AddDays(2);
            var desk = new DeskBrowser(_desk, page);

            await desk.SetCityTaxPerRoomNightAsync(2.50m);
            var booking = await desk.CreateReservationAsync(stay, arrival, departure);
            await desk.AddBookingCostAsync(booking, "Breakfast", 15m);
            await desk.AddBookingCostAsync(booking, "Parking", 10m);

            await desk.OpenFinanceAsync(booking);
            var extras = DeskBrowser.ParseMoney(await page.GetByTestId("finance-extras").InnerTextAsync());
            Assert.True(extras >= 30m, "Breakfast, parking, and city tax should raise extras. Saw " + extras);

            var finance = await _desk.Api.GetFinanceAsync(booking.Year, booking.Id!);
            Assert.Equal(200m, finance.StayTotal);
            Assert.True(finance.ExtraTotal >= 30m);
            Assert.Equal(finance.StayTotal + finance.ExtraTotal, finance.ChargesTotal);
            Assert.True(finance.TotalDue >= 230m);
        });
    }

    [Fact]
    public async Task DepositAndPayment_ReduceOpenBalance()
    {
        await RunAsync(nameof(DepositAndPayment_ReduceOpenBalance), async page =>
        {
            var stay = await SeedAsync();
            var booking = await CreateStayAsync(page, stay);
            var desk = new DeskBrowser(_desk, page);
            await desk.OpenFinanceAsync(booking);

            var dueBefore = DeskBrowser.ParseMoney(await page.GetByTestId("finance-total-due").InnerTextAsync());
            Assert.True(dueBefore > 0);

            await desk.TakeDepositAsync(40m);
            await Assertions.Expect(page.GetByTestId("finance-deposits")).ToContainTextAsync("40.00");
            var dueAfterDeposit = DeskBrowser.ParseMoney(await page.GetByTestId("finance-total-due").InnerTextAsync());
            Assert.Equal(dueBefore - 40m, dueAfterDeposit);

            await desk.TakePaymentAsync(50m);
            await Assertions.Expect(page.GetByTestId("finance-payments")).ToContainTextAsync("50.00");
            var dueAfterPayment = DeskBrowser.ParseMoney(await page.GetByTestId("finance-total-due").InnerTextAsync());
            Assert.Equal(dueAfterDeposit - 50m, dueAfterPayment);

            var finance = await _desk.Api.GetFinanceAsync(booking.Year, booking.Id!);
            Assert.Equal(40m, finance.DepositsHeld);
            Assert.Equal(50m, finance.PaymentsTotal);
        });
    }

    [Fact]
    public async Task CheckInAndCheckOut_WithOpenBalance_LeavesTheStayCheckedOut()
    {
        await RunAsync(nameof(CheckInAndCheckOut_WithOpenBalance_LeavesTheStayCheckedOut), async page =>
        {
            var stay = await SeedAsync();
            var booking = await CreateStayAsync(page, stay);
            var desk = new DeskBrowser(_desk, page);

            var before = await _desk.Api.GetFinanceAsync(booking.Year, booking.Id!);
            Assert.True(before.TotalDue > 0);

            await desk.CheckInAsync(booking);
            await desk.CheckOutAsync(booking);

            var stored = await _desk.Api.GetBookingAsync(booking.Year, booking.Id!);
            Assert.Equal("CheckedOut", stored.Status);
            Assert.NotNull(stored.ActualArrivalDate);
            Assert.NotNull(stored.ActualDepartureDate);

            var after = await _desk.Api.GetFinanceAsync(booking.Year, booking.Id!);
            Assert.True(after.TotalDue > 0, "Checkout with an open balance is allowed; the folio stays open.");

            await desk.OpenFinanceAsync(booking);
            var due = DeskBrowser.ParseMoney(await page.GetByTestId("finance-total-due").InnerTextAsync());
            Assert.True(due > 0);
        });
    }

    [Fact]
    public async Task IssueInvoice_ShowsNumberStateAndLedgerLines()
    {
        await RunAsync(nameof(IssueInvoice_ShowsNumberStateAndLedgerLines), async page =>
        {
            const string clerk = "E2E Clerk";
            var stay = await SeedAsync();
            var desk = new DeskBrowser(_desk, page);
            await desk.RequireProfileNameAsync("/booking-finance", clerk);
            var booking = await CreateStayAsync(page, stay);
            await desk.OpenFinanceAsync(booking);

            await page.GetByTestId("billing-issue").ClickAsync();
            await page.GetByTestId("billing-issue-confirm").WaitForAsync();
            await page.GetByTestId("billing-issue-yes").ClickAsync();
            await page.GetByTestId("billing-document").WaitForAsync();
            await Assertions.Expect(page.GetByTestId("billing-state")).ToContainTextAsync("Issued");
            var number = await page.GetByTestId("billing-document").GetAttributeAsync("data-number");
            Assert.False(string.IsNullOrWhiteSpace(number));
            Assert.Contains(booking.Year.ToString(), number);

            var documents = await _desk.Api.GetBillingDocumentsAsync(booking.Year, booking.Id!);
            var issued = Assert.Single(documents);
            Assert.Equal("Issued", issued.State);
            Assert.Equal(number, issued.Number);

            var lines = await _desk.Api.GetLedgerAsync(booking.Id!, Today().AddDays(-1), Today().AddDays(3));
            Assert.Contains(lines, line => string.Equals(line.EntryType, "billing_invoice", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(lines, line =>
                string.Equals(line.EntryType, "billing_invoice", StringComparison.OrdinalIgnoreCase)
                && string.Equals(line.CreatedBy, clerk, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task IssueGroupInvoice_ShowsNumberAndIssuedState()
    {
        await RunAsync(nameof(IssueGroupInvoice_ShowsNumberAndIssuedState), async page =>
        {
            var first = await SeedAsync();
            var second = await SeedAsync();
            var arrival = Today();
            var departure = arrival.AddDays(2);
            var group = "e2e-" + Guid.NewGuid().ToString("N")[..6];
            var lead = await _desk.Api.CreateGroupedStayAsync(first, arrival, departure, group);
            await _desk.Api.CreateGroupedStayAsync(second, arrival, departure, group);
            var desk = new DeskBrowser(_desk, page);
            await desk.RequireProfileNameAsync("/booking-finance", "E2E Clerk");
            await desk.OpenFinanceAsync(lead);

            await page.GetByTestId("billing-group-issue").ClickAsync();
            await page.GetByTestId("billing-document").WaitForAsync();
            await Assertions.Expect(page.GetByTestId("billing-state")).ToContainTextAsync("Issued");
            var documents = await _desk.Api.GetBillingDocumentsAsync(lead.Year, lead.Id!);
            Assert.Contains(documents, row => string.Equals(row.State, "Issued", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public async Task Ledger_ShowsStayChargeAndClerkOnPayment()
    {
        await RunAsync(nameof(Ledger_ShowsStayChargeAndClerkOnPayment), async page =>
        {
            const string clerk = "E2E Clerk";
            var stay = await SeedAsync();
            var desk = new DeskBrowser(_desk, page);
            await desk.RequireProfileNameAsync("/bookings", clerk);

            var booking = await CreateStayAsync(page, stay);
            await desk.OpenFinanceAsync(booking);
            await desk.TakePaymentAsync(25m);

            var from = Today().AddDays(-1);
            var to = Today().AddDays(3);
            var lines = await _desk.Api.GetLedgerAsync(booking.Id!, from, to);
            Assert.Contains(lines, line => string.Equals(line.EntryType, "booking_stay_charge", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(lines, line =>
                string.Equals(line.EntryType, "booking_payment", StringComparison.OrdinalIgnoreCase)
                && string.Equals(line.CreatedBy, clerk, StringComparison.Ordinal));

            await desk.OpenLedgerAsync(booking);
            await Assertions.Expect(page.GetByTestId("ledger-table")).ToContainTextAsync(clerk);
            await Assertions.Expect(page.Locator("[data-testid='ledger-line'][data-created-by='E2E Clerk']").First).ToBeVisibleAsync();
        });
    }

    [Fact]
    public async Task CancelReservation_MovesStayToCancelledBookings_AndKeepsLedgerLines()
    {
        await RunAsync(nameof(CancelReservation_MovesStayToCancelledBookings_AndKeepsLedgerLines), async page =>
        {
            var stay = await SeedAsync();
            var booking = await CreateStayAsync(page, stay);
            var desk = new DeskBrowser(_desk, page);

            await desk.OpenBookingAsync(booking);
            await page.GetByTestId("booking-cancel").ClickAsync();
            await desk.OpenAsync("/cancelled-bookings");
            await page.GetByTestId("cancelled-booking-item")
                .Filter(new LocatorFilterOptions { HasText = stay.LastName })
                .First
                .WaitForAsync();

            var lines = await _desk.Api.GetLedgerAsync(booking.Id!, Today().AddDays(-1), Today().AddDays(3));
            Assert.Contains(lines, line => string.Equals(line.EntryType, "booking_stay_charge", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public async Task NoShow_RequiresNotes_AndKeepsTheStayCharge()
    {
        await RunAsync(nameof(NoShow_RequiresNotes_AndKeepsTheStayCharge), async page =>
        {
            var stay = await SeedAsync();
            var booking = await CreateStayAsync(page, stay);
            var desk = new DeskBrowser(_desk, page);

            await desk.OpenBookingAsync(booking);
            await page.GetByTestId("booking-no-show").ClickAsync();
            await Assertions.Expect(page.GetByTestId("booking-error")).ToContainTextAsync("Notes");

            await page.GetByTestId("booking-notes").FillAsync("Guest did not arrive");
            await page.GetByTestId("booking-no-show").ClickAsync();

            var stored = await WaitForStatusAsync(booking, "NoShow");
            Assert.Equal("NoShow", stored.Status);

            var finance = await _desk.Api.GetFinanceAsync(booking.Year, booking.Id!);
            Assert.Equal(200m, finance.StayTotal);
        });
    }

    private async Task RunAsync(string name, Func<IPage, Task> body)
    {
        var folder = Path.Combine(_desk.ArtifactRoot, name);
        Directory.CreateDirectory(folder);
        await using var context = await _desk.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "en-US",
            ViewportSize = new ViewportSize { Width = 1440, Height = 900 }
        });
        await context.Tracing.StartAsync(new TracingStartOptions
        {
            Screenshots = true,
            Snapshots = true,
            Sources = true
        });
        if (!string.Equals(name, nameof(Ledger_ShowsStayChargeAndClerkOnPayment), StringComparison.Ordinal)
            && !string.Equals(name, nameof(IssueInvoice_ShowsNumberStateAndLedgerLines), StringComparison.Ordinal)
            && !string.Equals(name, nameof(IssueGroupInvoice_ShowsNumberAndIssuedState), StringComparison.Ordinal))
        {
            await context.AddInitScriptAsync("localStorage.setItem('hoteldruid.deskUser', 'E2E Desk');");
        }

        var page = await context.NewPageAsync();
        try
        {
            await body(page);
            await context.Tracing.StopAsync();
        }
        catch
        {
            try
            {
                await page.ScreenshotAsync(new PageScreenshotOptions
                {
                    Path = Path.Combine(folder, "failure.png"),
                    FullPage = true
                });
            }
            catch (PlaywrightException)
            {
            }

            await context.Tracing.StopAsync(new TracingStopOptions
            {
                Path = Path.Combine(folder, "trace.zip")
            });
            throw;
        }
    }

    private Task<StayScenario> SeedAsync()
        => _desk.Api.SeedStayCatalogAsync(Guid.NewGuid().ToString("N")[..8]);

    private async Task<BookingResponse> CreateStayAsync(IPage page, StayScenario stay)
    {
        var arrival = Today();
        var departure = arrival.AddDays(2);
        return await new DeskBrowser(_desk, page).CreateReservationAsync(stay, arrival, departure);
    }

    private async Task<BookingResponse> WaitForStatusAsync(BookingResponse booking, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        BookingResponse stored = booking;
        while (DateTime.UtcNow < deadline)
        {
            stored = await _desk.Api.GetBookingAsync(booking.Year, booking.Id!);
            if (string.Equals(stored.Status, status, StringComparison.OrdinalIgnoreCase))
                return stored;
            await Task.Delay(200);
        }

        return stored;
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Today);
}
