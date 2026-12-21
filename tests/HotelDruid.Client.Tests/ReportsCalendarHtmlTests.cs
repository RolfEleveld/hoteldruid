using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using ReportsPage = HotelDruid.Client.Pages.Reports;
using CalendarHtmlReportPage = HotelDruid.Client.Pages.CalendarHtmlReport;

namespace HotelDruid.Client.Tests;

public class ReportsCalendarHtmlTests : BunitContext
{
    [Fact]
    public void ReportsCatalogue_ListsTheMonthlyCalendarHtmlExport()
    {
        ReportsCalendarHtmlTestHost.Register(this);

        var page = Render<ReportsPage>();

        page.WaitForAssertion(() =>
        {
            page.Markup.Should().Contain("reports.calendarHtml.title");
            page.Markup.Should().Contain("reports.calendarHtml.blurb");
            page.FindAll("a.report-catalog-item")
                .Select(link => link.GetAttribute("href"))
                .Should()
                .Contain("/reports/calendar-html");
        });
    }

    [Fact]
    public void CalendarHtmlReport_BuildsTheReportsDownloadUrlForTheSelectedMonthAndBuildings()
    {
        var today = HotelClock.BusinessToday;
        var handler = ReportsCalendarHtmlTestHost.Register(this, ["A", "B"]);

        var page = Render<CalendarHtmlReportPage>();

        page.WaitForAssertion(() =>
        {
            page.Find(".reports-calendar-html-export").Should().NotBeNull();
            page.FindAll(".reports-calendar-html-building").Should().HaveCount(2);
            page.Find("#reports-calendar-html-building-A").HasAttribute("checked").Should().BeTrue();
            page.Find("#reports-calendar-html-building-B").HasAttribute("checked").Should().BeTrue();
            page.Find("a[href='/reports']").Should().NotBeNull();
        });

        page.Find(".reports-calendar-html-year").Change(today.Year.ToString());
        page.Find(".reports-calendar-html-month").Change(today.Month.ToString());
        page.Find(".reports-calendar-html-export").Click();

        page.WaitForAssertion(() =>
        {
            handler.RequestedUris.Should().Contain(uri =>
                uri.StartsWith("/api/reports/calendar-html?", StringComparison.OrdinalIgnoreCase)
                && uri.Contains($"year={today.Year}", StringComparison.Ordinal)
                && uri.Contains($"month={today.Month}", StringComparison.Ordinal)
                && uri.Contains("buildings=A", StringComparison.Ordinal)
                && uri.Contains("buildings=B", StringComparison.Ordinal)
                && uri.Contains("lang=en", StringComparison.Ordinal));
            handler.RequestedUris.Should().NotContain(uri =>
                uri.StartsWith("/api/calendar/export/html", StringComparison.OrdinalIgnoreCase));
            page.FindAll(".reports-calendar-html-error").Should().BeEmpty();
        });
    }

    [Fact]
    public void CalendarHtmlReport_UsesTheSavedHomePropertyWhenPresent()
    {
        var storage = new ReportsMemoryBrowserStorage();
        storage.Local["hoteldruid.profile"] = """{"defaultBuilding":"B"}""";
        ReportsCalendarHtmlTestHost.Register(this, ["A", "B"], storage);

        var page = Render<CalendarHtmlReportPage>();

        page.WaitForAssertion(() =>
        {
            page.Find("#reports-calendar-html-building-B").HasAttribute("checked").Should().BeTrue();
            page.Find("#reports-calendar-html-building-A").HasAttribute("checked").Should().BeFalse();
        });
    }
}

internal sealed class ReportsCalendarHtmlMockHandler : HttpMessageHandler
{
    private readonly string[] buildings;

    public List<string> RequestedUris { get; } = new();

    public ReportsCalendarHtmlMockHandler(string[] buildings)
    {
        this.buildings = buildings;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri;
        var path = uri?.AbsolutePath ?? string.Empty;
        RequestedUris.Add(uri?.PathAndQuery ?? path);

        if (request.Method == HttpMethod.Get && path.Equals("/api/reports/calendar-html/buildings", StringComparison.OrdinalIgnoreCase))
        {
            return JsonResponse(buildings);
        }

        if (request.Method == HttpMethod.Get && path.Equals("/api/reports/calendar-html", StringComparison.OrdinalIgnoreCase))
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

    private static Task<HttpResponseMessage> JsonResponse(object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }
}

internal sealed class ReportsMemoryBrowserStorage : IBrowserStorage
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

internal static class ReportsCalendarHtmlTestHost
{
    public static ReportsCalendarHtmlMockHandler Register(BunitContext context, string[]? buildings = null, IBrowserStorage? storage = null)
    {
        context.Services.AddClientLocalizationTestSupport();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var deskUser = new Mock<IDeskUserService>();
        deskUser.SetupGet(x => x.Name).Returns((string?)null);
        context.Services.AddScoped(_ => deskUser.Object);
        context.Services.AddSingleton(storage ?? new ReportsMemoryBrowserStorage());
        context.Services.AddScoped<IDeskPreferenceStore, DeskPreferenceStore>();

        var handler = new ReportsCalendarHtmlMockHandler(buildings ?? ["A", "B"]);
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/")
        };

        context.Services.AddSingleton(httpClient);
        context.Services.AddScoped<ICalendarHtmlExportApiService, CalendarHtmlExportApiService>();
        return handler;
    }
}
