using System.Globalization;
using Microsoft.Playwright;

namespace HotelDruid.Shots;

static class Program
{
    const int Width = 1440;
    const int Height = 1000;

    const string CultureKey = "hoteldruid.ui.culture";

    sealed record PageShot(string Name, string File, string Href, string Ready, string Culture, string Marker, int TimeoutMs);

    static readonly PageShot[] Pages =
    [
        new("Desk", "desk.png", "", ".reservation-widget-item", "en", "Hotel Management Control Center", 180_000),
        new("Reservations", "reservations.png", "bookings", ".bookings-manager .col-md-3 button.list-group-item", "en", "Bookings", 180_000),
        new("Rooms", "rooms.png", "rooms", ".rooms-manager button.list-group-item", "es", "Habitaciones Principales", 180_000),
        new("Calendar", "calendar.png", "calendar", ".calendar-room-cell", "it", "Mesi", 300_000),
        new("Ledger", "ledger.png", "ledger", ".col-md-9 table.table tbody tr", "de", "Hauptbuch", 300_000),
    ];

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help")
            {
                Console.WriteLine("HotelDruid.Shots --base-url <url> --out <folder>");
                return args.Length == 0 ? 1 : 0;
            }

            return await CaptureAsync(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static async Task<int> CaptureAsync(string[] args)
    {
        string? baseUrl = null;
        string? outDir = null;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new InvalidOperationException($"Missing value for {args[i]}.");
            switch (args[i])
            {
                case "--base-url": baseUrl = Next(); break;
                case "--out": outDir = Next(); break;
                default: throw new InvalidOperationException($"Unknown argument {args[i]}.");
            }
        }

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(outDir))
            throw new InvalidOperationException("--base-url and --out are required.");

        Directory.CreateDirectory(outDir);
        var root = baseUrl.TrimEnd('/');

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args = ["--hide-scrollbars"]
        });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            Locale = "en-US",
            ColorScheme = ColorScheme.Light,
            ReducedMotion = ReducedMotion.Reduce,
            ViewportSize = new ViewportSize { Width = Width, Height = Height },
            DeviceScaleFactor = 1
        });
        await context.AddInitScriptAsync("localStorage.setItem('hoteldruid.deskUser', 'Shot Desk');");
        var page = await context.NewPageAsync();

        foreach (var shot in Pages)
        {
            var href = shot.Name == "Calendar" ? CurrentMonthHref() : shot.Href;
            var url = href.Length == 0 ? root + "/" : root + "/" + href;
            page.SetDefaultTimeout(shot.TimeoutMs);
            page.SetDefaultNavigationTimeout(shot.TimeoutMs);
            Console.WriteLine($"Capture {shot.Name} ({shot.Culture})");
            await page.GotoAsync(url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = shot.TimeoutMs
            });
            await page.EvaluateAsync(
                "values => localStorage.setItem(values.key, values.culture)",
                new { key = CultureKey, culture = shot.Culture });
            try
            {
                await page.ReloadAsync(new PageReloadOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = shot.TimeoutMs
                });
                await page.Locator("a.hotel-brand").Filter(new LocatorFilterOptions { HasText = "Hotel Belvedere" }).WaitForAsync();
                await page.GetByText(shot.Marker, new PageGetByTextOptions { Exact = false }).First.WaitForAsync();
                await page.Locator(shot.Ready).First.WaitForAsync();
                if (shot.Name == "Calendar")
                    await WaitForCurrentMonthAsync(page, shot.Culture);
            }
            catch (System.TimeoutException)
            {
                throw new InvalidOperationException($"The {shot.Name} picture was not ready at {url}. The desk has to be Hotel Belvedere, with that page filled in.");
            }

            await page.WaitForTimeoutAsync(1000);
            var path = Path.Combine(outDir, shot.File);
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = path,
                Type = ScreenshotType.Png,
                Animations = ScreenshotAnimations.Disabled,
                Caret = ScreenshotCaret.Hide
            });
            Console.WriteLine($"  {path}");
        }

        return 0;
    }

    static string CurrentMonthHref()
    {
        var today = DateTime.Today;
        return $"calendar/{today.Year}/{today.Month}";
    }

    static async Task WaitForCurrentMonthAsync(IPage page, string culture)
    {
        var title = DateTime.Today.ToString("MMMM yyyy", CultureInfo.GetCultureInfo(culture));
        await page.Locator("h3.panel-title").Filter(new LocatorFilterOptions { HasText = title }).WaitForAsync();
        await page.Locator(".calendar-day-cell.is-occupied").First.WaitForAsync();
        await page.Locator(".calendar-day-cell.is-reserved").First.WaitForAsync();
        await page.Locator(".calendar-month-item.active").ScrollIntoViewIfNeededAsync();
    }
}
