using System.Globalization;
using System.Net.Http;

namespace HotelDruid.Client.Services;

public interface ICalendarHtmlExportApiService
{
    const string CalendarPath = "/api/calendar/export/html";
    const string ReportsPath = "/api/reports/calendar-html";

    Task<CalendarHtmlExportDownload> DownloadAsync(
        int year,
        int month,
        IEnumerable<string> buildings,
        string? language = null,
        string? path = null);

    static string BuildQuery(int year, int month, IEnumerable<string> buildings, string? language = null)
    {
        var query = new List<string>
        {
            $"year={year.ToString(CultureInfo.InvariantCulture)}",
            $"month={month.ToString(CultureInfo.InvariantCulture)}"
        };

        foreach (var building in buildings)
        {
            query.Add("buildings=" + Uri.EscapeDataString(building ?? string.Empty));
        }

        if (!string.IsNullOrWhiteSpace(language))
        {
            query.Add("lang=" + Uri.EscapeDataString(language));
        }

        return string.Join("&", query);
    }

    static string BuildUrl(string path, int year, int month, IEnumerable<string> buildings, string? language = null)
        => path + "?" + BuildQuery(year, month, buildings, language);
}

public sealed record CalendarHtmlExportDownload(string FileName, string Html);

public sealed class CalendarHtmlExportApiService : ICalendarHtmlExportApiService
{
    private readonly HttpClient _httpClient;

    public CalendarHtmlExportApiService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<CalendarHtmlExportDownload> DownloadAsync(
        int year,
        int month,
        IEnumerable<string> buildings,
        string? language = null,
        string? path = null)
    {
        var endpoint = string.IsNullOrWhiteSpace(path) ? ICalendarHtmlExportApiService.CalendarPath : path;
        var response = await _httpClient.GetAsync(ICalendarHtmlExportApiService.BuildUrl(endpoint, year, month, buildings, language));
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
            ?? $"calendar-{year:0000}-{month:00}.html";
        return new CalendarHtmlExportDownload(fileName, html);
    }
}
