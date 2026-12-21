using System.Net;
using System.Text;
using System.Text.Json;
using HotelDruid.Shared.CalendarHtmlExport;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class CalendarHtmlExportApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), $"api-calendar-html-export-{Guid.NewGuid()}");
        Directory.CreateDirectory(_testDataRoot);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _testDataRoot));
        _client = _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_testDataRoot))
        {
            try { Directory.Delete(_testDataRoot, true); } catch { }
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExportHtml_ReturnsStandaloneCalendarForTheSelectedMonthAndBuildings()
    {
        var roomA = await CreateRoomAsync("101", "A");
        var roomB = await CreateRoomAsync("201", "B");
        var guestA = await CreateClientAsync("Müller", "Anna");
        var guestB = await CreateClientAsync("Rossi", "Luca");
        await CreateBookingAsync(guestA, roomA, "2026-06-02", "2026-06-05", actualArrival: null, expectedGuests: 2);
        var stayId = await CreateBookingAsync(guestB, roomA, "2026-06-10", "2026-06-13", actualArrival: "2026-06-10", expectedGuests: 3, actualGuests: 2);
        await CreateBookingAsync(guestB, roomB, "2026-06-04", "2026-06-07", actualArrival: null, expectedGuests: 1);

        var response = await _client.GetAsync("/api/calendar/export/html?year=2026&month=6&buildings=A&lang=en");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Contains("calendar-2026-06.html", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Müller, Anna", html, StringComparison.Ordinal);
        Assert.Contains("Rossi, Luca", html, StringComparison.Ordinal);
        Assert.Contains("background-color:#ffe066", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("background-color:#38bdf8", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[2/3]", html, StringComparison.Ordinal);
        Assert.Contains("101", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">201<", html, StringComparison.Ordinal);
        Assert.Contains("Buildings: A", html, StringComparison.Ordinal);
        Assert.Contains("June 2026", html, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(stayId));
    }

    [Fact]
    public async Task ExportHtml_RejectsAnInvalidMonth()
    {
        var response = await _client.GetAsync("/api/calendar/export/html?year=2026&month=13");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReportsCalendarHtml_ReturnsTheSameStandaloneExportAsTheCalendarEndpoint()
    {
        var roomA = await CreateRoomAsync("101", "A");
        var guestA = await CreateClientAsync("Müller", "Anna");
        await CreateBookingAsync(guestA, roomA, "2026-06-02", "2026-06-05", actualArrival: null, expectedGuests: 2);

        var calendar = await _client.GetAsync("/api/calendar/export/html?year=2026&month=6&buildings=A&lang=en");
        var reports = await _client.GetAsync("/api/reports/calendar-html?year=2026&month=6&buildings=A&lang=en");
        var calendarHtml = await calendar.Content.ReadAsStringAsync();
        var reportsHtml = await reports.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, calendar.StatusCode);
        Assert.Equal(HttpStatusCode.OK, reports.StatusCode);
        Assert.Equal("text/html", reports.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", reports.Content.Headers.ContentType?.CharSet);
        Assert.Contains("calendar-2026-06.html", reports.Content.Headers.ContentDisposition?.FileNameStar ?? reports.Content.Headers.ContentDisposition?.FileName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(calendarHtml, reportsHtml);
        Assert.Contains("Müller, Anna", reportsHtml, StringComparison.Ordinal);
        Assert.Contains("June 2026", reportsHtml, StringComparison.Ordinal);
        Assert.Contains("<!DOCTYPE html>", reportsHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReportsCalendarHtmlBuildings_ReturnsDistinctSortedBuildingNames()
    {
        await CreateRoomAsync("201", "B");
        await CreateRoomAsync("101", "A");
        await CreateRoomAsync("102", "A");
        await CreateRoomAsync("9", "");

        var response = await _client.GetAsync("/api/reports/calendar-html/buildings");
        var buildings = JsonSerializer.Deserialize<string[]>(await response.Content.ReadAsStringAsync(), Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(buildings);
        Assert.Equal(new[] { "A", "B", "" }, buildings);
    }

    [Fact]
    public async Task ExportHtml_UsesGermanLabelsWhenRequested()
    {
        await CreateRoomAsync("101", "A");
        var response = await _client.GetAsync("/api/calendar/export/html?year=2026&month=6&lang=de");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Zimmerkalender", html, StringComparison.Ordinal);
        Assert.Contains(CalendarStateColors.Reserved, html, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> CreateRoomAsync(string name, string house)
    {
        var response = await _client.PostAsync("/api/rooms", JsonBody(new { Name = name, Capacity = 2, HouseNumber = house }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var room = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(), Json);
        return ReadId(room);
    }

    private async Task<string> CreateClientAsync(string lastName, string firstName)
    {
        var response = await _client.PostAsync("/api/clients", JsonBody(new { LastName = lastName, FirstName = firstName }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var client = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(), Json);
        return ReadId(client);
    }

    private async Task<string> CreateBookingAsync(
        string clientId,
        string roomId,
        string arrival,
        string departure,
        string? actualArrival,
        int expectedGuests,
        int? actualGuests = null)
    {
        var response = await _client.PostAsync("/api/bookings", JsonBody(new
        {
            Year = 2026,
            ClientId = clientId,
            RoomId = roomId,
            ArrivalDate = arrival,
            DepartureDate = departure,
            Status = string.IsNullOrWhiteSpace(actualArrival) ? "Confirmed" : "CheckedIn",
            ExpectedGuestCount = expectedGuests,
            ActualArrivalDate = actualArrival,
            ActualGuestCount = string.IsNullOrWhiteSpace(actualArrival) ? (int?)null : actualGuests ?? expectedGuests
        }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var booking = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(), Json);
        return ReadId(booking);
    }

    private static StringContent JsonBody(object value)
        => new(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json");

    private static string ReadId(JsonElement element)
        => element.TryGetProperty("Id", out var pascal) ? pascal.GetString()!
            : element.GetProperty("id").GetString()!;
}
