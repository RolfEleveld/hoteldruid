using System.Diagnostics;
using Microsoft.Playwright;

namespace HotelDruid.Performance;

static class Screens
{
    sealed record PageCheck(string Name, string Href, string Ready, bool Change);

    static readonly PageCheck[] Pages =
    [
        new("Home", "", ".landing-hero", false),
        new("Rooms", "rooms", ".rooms-manager button.list-group-item", true),
        new("Guests", "clients", ".clients-manager button.list-group-item", true),
        new("Stays", "bookings", ".bookings-manager .col-md-3 button.list-group-item", true),
        new("Calendar", "calendar", ".calendar-room-cell, .calendar-manager .alert", false),
        new("Ledger", "ledger", ".col-md-9 table.table, .col-md-9 > p.text-muted", false),
        new("Extra costs", "extra-costs", ".col-md-3 .list-group-item, .col-md-3 > p.text-muted", false),
        new("Assets", "assets", ".assets-manager .list-group-item, .assets-manager .alert", false),
        new("Warehouses", "warehouses", ".warehouses-manager button.list-group-item, .warehouses-manager .alert", false),
        new("Hotel link", "link", "h1", false),
    ];

    public static async Task<List<ScreenReport>> RunAsync(string baseUrl, bool includeLink)
    {
        var results = new List<ScreenReport>();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "en-US",
            ViewportSize = new ViewportSize { Width = 1440, Height = 900 }
        });
        await context.AddInitScriptAsync("localStorage.setItem('hoteldruid.deskUser', 'Performance Desk');");
        var tracePath = Environment.GetEnvironmentVariable("HOTELDRUID_PERF_TRACE");
        var tracing = !string.IsNullOrWhiteSpace(tracePath);
        if (tracing)
        {
            await context.Tracing.StartAsync(new TracingStartOptions
            {
                Screenshots = true,
                Snapshots = true,
                Sources = true
            });
        }
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(120_000);
        var opened = false;
        var failed = false;

        foreach (var check in Pages)
        {
            if (check.Name == "Hotel link" && !includeLink)
                continue;
            var report = new ScreenReport { Name = check.Name, Path = "/" + check.Href };
            try
            {
                var clock = Stopwatch.StartNew();
                if (!opened)
                {
                    await page.GotoAsync(baseUrl.TrimEnd('/') + "/", new PageGotoOptions
                    {
                        WaitUntil = WaitUntilState.DOMContentLoaded,
                        Timeout = 180_000
                    });
                    await page.WaitForSelectorAsync(".landing-hero", new PageWaitForSelectorOptions { Timeout = 180_000 });
                    opened = true;
                    if (check.Href.Length > 0)
                        clock.Restart();
                }
                if (check.Href.Length > 0)
                    await OpenSectionAsync(page, check.Href);
                var readyTimeout = check.Name is "Ledger" or "Calendar" or "Stays" ? 600_000 : 180_000;
                await page.WaitForSelectorAsync(check.Ready, new PageWaitForSelectorOptions { Timeout = readyTimeout });
                clock.Stop();
                report.LookupMilliseconds = clock.ElapsedMilliseconds;
                Console.WriteLine($"  screen {check.Name}: {report.LookupMilliseconds} ms");

                if (check.Change)
                {
                    var (milliseconds, validated, error) = check.Name switch
                    {
                        "Rooms" => await ChangeRoomAsync(page),
                        "Guests" => await ChangeGuestAsync(page),
                        "Stays" => await ChangeStayAsync(page),
                        _ => (0L, false, "This screen has no change.")
                    };
                    report.ChangeMilliseconds = milliseconds;
                    report.Validated = validated;
                    report.Error = error;
                    Console.WriteLine($"  screen {check.Name} change: {milliseconds} ms, validated {validated}");
                }
            }
            catch (Exception ex)
            {
                failed = true;
                report.Error = ex.Message;
                Console.WriteLine($"  screen {check.Name} failed: {ex.Message}");
            }
            if (report.Error is not null || report.Validated == false)
                failed = true;
            results.Add(report);
        }

        if (tracing)
        {
            if (failed && !string.IsNullOrWhiteSpace(tracePath))
            {
                var directory = Path.GetDirectoryName(tracePath);
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory);
                await context.Tracing.StopAsync(new TracingStopOptions { Path = tracePath });
                Console.WriteLine($"  screen trace: {tracePath}");
            }
            else
            {
                await context.Tracing.StopAsync();
            }
        }

        return results;
    }

    public static async Task<int> RepeatRoomChangeAsync(string baseUrl, int attempts)
    {
        var passed = 0;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "en-US",
                ViewportSize = new ViewportSize { Width = 1440, Height = 900 }
            });
            await context.AddInitScriptAsync("localStorage.setItem('hoteldruid.deskUser', 'Performance Desk');");
            var tracePath = Environment.GetEnvironmentVariable("HOTELDRUID_PERF_TRACE");
            var tracing = !string.IsNullOrWhiteSpace(tracePath);
            if (tracing)
            {
                await context.Tracing.StartAsync(new TracingStartOptions
                {
                    Screenshots = true,
                    Snapshots = true,
                    Sources = true
                });
            }

            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(120_000);
            var ok = false;
            try
            {
                await page.GotoAsync(baseUrl.TrimEnd('/') + "/", new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 180_000
                });
                await page.WaitForSelectorAsync(".landing-hero", new PageWaitForSelectorOptions { Timeout = 180_000 });
                await OpenSectionAsync(page, "rooms");
                await page.WaitForSelectorAsync(".rooms-manager button.list-group-item", new PageWaitForSelectorOptions { Timeout = 180_000 });
                var (milliseconds, validated, error) = await ChangeRoomAsync(page);
                ok = validated && error is null;
                Console.WriteLine($"  rooms repeat {attempt}/{attempts}: {(ok ? "pass" : "fail")} {milliseconds} ms {error}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  rooms repeat {attempt}/{attempts}: fail {ex.Message}");
            }

            if (tracing)
            {
                if (!ok && !string.IsNullOrWhiteSpace(tracePath))
                {
                    var directory = Path.GetDirectoryName(tracePath);
                    if (!string.IsNullOrWhiteSpace(directory))
                        Directory.CreateDirectory(directory);
                    var failedTrace = Path.Combine(directory ?? ".", $"rooms-repeat-{attempt}.zip");
                    await context.Tracing.StopAsync(new TracingStopOptions { Path = failedTrace });
                    Console.WriteLine($"  rooms repeat trace: {failedTrace}");
                }
                else
                {
                    await context.Tracing.StopAsync();
                }
            }

            if (ok)
                passed++;
        }

        Console.WriteLine($"  rooms repeat pass rate: {passed}/{attempts}");
        return passed;
    }

    static async Task OpenSectionAsync(IPage page, string href)
    {
        await page.Locator("button.app-nav-toggle").ClickAsync();
        await page.Locator($"aside a[href='{href}']").ClickAsync();
    }

    static async Task<(long Milliseconds, bool Validated, string? Error)> ChangeRoomAsync(IPage page)
    {
        var marker = "perf-" + Guid.NewGuid().ToString("N")[..12];
        await page.Locator(".rooms-manager button.list-group-item").First.ClickAsync();
        var comments = page.Locator(".rooms-manager div.mb-3").Filter(new LocatorFilterOptions
        {
            Has = page.Locator("label", new PageLocatorOptions { HasText = "Comments" })
        }).Locator("textarea");
        await comments.FillAsync(marker);
        var clock = Stopwatch.StartNew();
        await page.Locator(".rooms-manager").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.Locator(".rooms-manager span.badge.bg-success", new PageLocatorOptions { HasText = "Saved" }).WaitForAsync();
        clock.Stop();
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 180_000 });
        await page.WaitForSelectorAsync(".rooms-manager button.list-group-item", new PageWaitForSelectorOptions { Timeout = 180_000 });
        await page.Locator(".rooms-manager button.list-group-item").First.ClickAsync();
        var value = await comments.InputValueAsync();
        var matched = string.Equals(value, marker, StringComparison.Ordinal);
        return (clock.ElapsedMilliseconds, matched, matched ? null : "The room screen did not show the saved comment.");
    }

    static async Task<(long Milliseconds, bool Validated, string? Error)> ChangeGuestAsync(IPage page)
    {
        var list = page.Locator(".clients-manager button.list-group-item");
        if (await list.CountAsync() == 0)
            return (0, false, "No guest was listed for the open dates.");
        var marker = "perf-" + Guid.NewGuid().ToString("N")[..12];
        await list.First.ClickAsync();
        var notes = page.Locator(".clients-manager textarea").Last;
        await notes.FillAsync(marker);
        await notes.DispatchEventAsync("input");
        await notes.DispatchEventAsync("change");
        var clock = Stopwatch.StartNew();
        await page.Locator(".clients-manager").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.Locator(".clients-manager span.badge.bg-success", new PageLocatorOptions { HasText = "Saved" }).WaitForAsync();
        clock.Stop();
        var value = await notes.InputValueAsync();
        var matched = string.Equals(value, marker, StringComparison.Ordinal);
        return (clock.ElapsedMilliseconds, matched, matched ? null : "The guest screen did not keep the saved note.");
    }

    static async Task<(long Milliseconds, bool Validated, string? Error)> ChangeStayAsync(IPage page)
    {
        var list = page.Locator(".bookings-manager .col-md-3 button.list-group-item");
        if (await list.CountAsync() == 0)
            return (0, false, "No stay was listed for the open dates.");
        var marker = "perf-" + Guid.NewGuid().ToString("N")[..12];
        var lines = (await list.First.InnerTextAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var label = lines.FirstOrDefault(line => line.Contains('·')) ?? lines.FirstOrDefault() ?? "";
        await list.First.ClickAsync();
        await page.GetByText("Edit Booking").WaitForAsync();
        var notes = page.Locator(".bookings-manager .col-md-6 div.col-12").Filter(new LocatorFilterOptions
        {
            Has = page.Locator("label.form-label", new PageLocatorOptions { HasTextString = "Notes" })
        }).Locator("input").Last;
        await notes.FillAsync(marker);
        await notes.DispatchEventAsync("change");
        await notes.PressAsync("Tab");
        var save = page.Locator(".bookings-manager .panel-footer button.btn-primary");
        var clock = Stopwatch.StartNew();
        var putWait = page.WaitForResponseAsync(
            response => response.Request.Method == "PUT" && response.Url.Contains("/api/bookings/", StringComparison.OrdinalIgnoreCase),
            new PageWaitForResponseOptions { Timeout = 20_000 });
        await save.EvaluateAsync("button => button.click()");
        IResponse? put = null;
        try
        {
            put = await putWait;
        }
        catch (TimeoutException)
        {
            clock.Stop();
            return (clock.ElapsedMilliseconds, false, "The save did not reach the hotel.");
        }

        if (put is null || !put.Ok)
        {
            clock.Stop();
            var detail = put is null ? "no response" : "HTTP " + put.Status;
            return (clock.ElapsedMilliseconds, false, "The stay was not saved. " + detail);
        }

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 180_000 });
        await page.WaitForSelectorAsync(".bookings-manager .col-md-3 button.list-group-item", new PageWaitForSelectorOptions { Timeout = 180_000 });
        var again = page.Locator(".bookings-manager .col-md-3 button.list-group-item", new PageLocatorOptions { HasText = label }).First;
        await again.ClickAsync();
        await page.GetByText("Edit Booking").WaitForAsync();
        var value = await notes.InputValueAsync();
        clock.Stop();
        var matched = string.Equals(value, marker, StringComparison.Ordinal);
        return (clock.ElapsedMilliseconds, matched, matched ? null : "The stay screen did not show the saved note.");
    }
}
