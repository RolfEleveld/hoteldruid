using System.Globalization;
using System.Text.RegularExpressions;
using HotelDruid.Shared.CalendarHtmlExport;

namespace HotelDruid.Api.Tests.Unit;

public class CalendarHtmlExportBuilderTests
{
    [Fact]
    public void Build_UsesCalendarStateBaseColorsAndExcelTableMarkup()
    {
        var html = BuildSample().Html;

        Assert.Contains("<meta charset=\"utf-8\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("xmlns:x=\"urn:schemas-microsoft-com:office:excel\"", html, StringComparison.Ordinal);
        Assert.Contains("x:Orientation=\"Landscape\"", html, StringComparison.Ordinal);
        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("background-color:#ffe066", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("background-color:#38bdf8", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("var(--", html, StringComparison.Ordinal);
        Assert.DoesNotContain("display:flex", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display:grid", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_GivesDifferentReservationsInTheSameStateDistinctTones()
    {
        var html = CalendarHtmlExportBuilder.Build(new CalendarHtmlExportRequest(
            2026,
            6,
            "Hotel Belvedere",
            null,
            [new CalendarExportRoom("r1", "101", "A")],
            [
                Reserved("b1", "c1", "r1", "2026-06-02", "2026-06-05"),
                Reserved("b2", "c2", "r1", "2026-06-05", "2026-06-08")
            ],
            [
                new CalendarExportGuest("c1", "Müller", "Anna"),
                new CalendarExportGuest("c2", "Rossi", "Luca")
            ])).Html;

        var backgrounds = ReservationBackgrounds(html);
        Assert.True(backgrounds.Count >= 2);
        Assert.Equal(2, backgrounds.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("#ffe066", backgrounds, StringComparer.OrdinalIgnoreCase);
        foreach (var background in backgrounds)
        {
            Assert.True(CalendarTonePalette.ContrastRatio(background, CalendarTonePalette.ReadableText(background)) >= 4.5);
        }
    }

    [Fact]
    public void Build_ShowsStayingGuestNameAndReservationTags()
    {
        var html = CalendarHtmlExportBuilder.Build(new CalendarHtmlExportRequest(
            2026,
            6,
            "Hotel Belvedere",
            ["A"],
            [new CalendarExportRoom("r1", "101", "A")],
            [
                new CalendarExportBooking(
                    "stay-1",
                    "c1",
                    "r1",
                    new DateOnly(2026, 6, 10),
                    new DateOnly(2026, 6, 13),
                    new DateOnly(2026, 6, 10),
                    OpenDue: 40.00m,
                    ExpectedGuestCount: 3,
                    ActualGuestCount: 2)
            ],
            [new CalendarExportGuest("c1", "Bianchi", "Giulia")])).Html;

        Assert.Contains("Bianchi, Giulia", html, StringComparison.Ordinal);
        Assert.Contains("[due 40.00]", html, StringComparison.Ordinal);
        Assert.Contains("[2/3]", html, StringComparison.Ordinal);
        Assert.Contains("colspan=\"3\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_HtmlEncodesGuestNamesAndTags()
    {
        var html = CalendarHtmlExportBuilder.Build(new CalendarHtmlExportRequest(
            2026,
            6,
            "Hotel <script>",
            null,
            [new CalendarExportRoom("r1", "101 & 102", "A")],
            [Reserved("b1", "c1", "r1", "2026-06-02", "2026-06-04")],
            [new CalendarExportGuest("c1", "Müller <x>", "Ann & Bo")])).Html;

        Assert.Contains("Müller &lt;x&gt;, Ann &amp; Bo", html, StringComparison.Ordinal);
        Assert.Contains("Hotel &lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("101 &amp; 102", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Müller", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ClipsStaysToTheExportedMonth()
    {
        var html = CalendarHtmlExportBuilder.Build(new CalendarHtmlExportRequest(
            2026,
            2,
            "Hotel",
            null,
            [new CalendarExportRoom("r1", "101", "A")],
            [
                Reserved("before", "c1", "r1", "2026-01-30", "2026-02-03"),
                Reserved("after", "c2", "r1", "2026-02-27", "2026-03-03")
            ],
            [
                new CalendarExportGuest("c1", "Early", "Guest"),
                new CalendarExportGuest("c2", "Late", "Guest")
            ])).Html;

        Assert.Contains("Early, Guest", html, StringComparison.Ordinal);
        Assert.Contains("Late, Guest", html, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("January", html, StringComparison.Ordinal);
        Assert.Contains("February 2026", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_KeepsSameDayTurnoverOnSeparateCells()
    {
        var html = CalendarHtmlExportBuilder.Build(new CalendarHtmlExportRequest(
            2026,
            6,
            "Hotel",
            null,
            [new CalendarExportRoom("r1", "101", "A")],
            [
                Reserved("out", "c1", "r1", "2026-06-01", "2026-06-04"),
                Reserved("in", "c2", "r1", "2026-06-04", "2026-06-06")
            ],
            [
                new CalendarExportGuest("c1", "Checkout", "Guest"),
                new CalendarExportGuest("c2", "Checkin", "Guest")
            ])).Html;

        Assert.Contains("Checkout, Guest", html, StringComparison.Ordinal);
        Assert.Contains("Checkin, Guest", html, StringComparison.Ordinal);
        Assert.Contains("colspan=\"3\"", html, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_FiltersRoomsBySelectedBuildings()
    {
        var html = CalendarHtmlExportBuilder.Build(new CalendarHtmlExportRequest(
            2026,
            6,
            "Hotel",
            ["A"],
            [
                new CalendarExportRoom("r1", "101", "A"),
                new CalendarExportRoom("r2", "201", "B")
            ],
            [
                Reserved("a", "c1", "r1", "2026-06-02", "2026-06-04"),
                Reserved("b", "c2", "r2", "2026-06-02", "2026-06-04")
            ],
            [
                new CalendarExportGuest("c1", "Alpha", "Guest"),
                new CalendarExportGuest("c2", "Bravo", "Guest")
            ])).Html;

        Assert.Contains("101", html, StringComparison.Ordinal);
        Assert.Contains("Alpha, Guest", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">201<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Bravo, Guest", html, StringComparison.Ordinal);
        Assert.Contains("Buildings: A", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_LocalizesHeaderForGermanItalianAndSpanish()
    {
        var request = SampleRequest();
        Assert.Contains("Zimmerkalender", CalendarHtmlExportBuilder.Build(request with { Language = "de" }).Html, StringComparison.Ordinal);
        Assert.Contains("Calendario camere", CalendarHtmlExportBuilder.Build(request with { Language = "it" }).Html, StringComparison.Ordinal);
        Assert.Contains("Calendario de habitaciones", CalendarHtmlExportBuilder.Build(request with { Language = "es" }).Html, StringComparison.Ordinal);
        Assert.Contains("Juni 2026", CalendarHtmlExportBuilder.Build(request with { Language = "de" }).Html, StringComparison.Ordinal);
    }

    [Fact]
    public void TonePalette_KeepsTheCalendarBaseColorAsTheFirstTone()
    {
        Assert.Equal("#ffe066", CalendarTonePalette.Tone(CalendarExportState.Reserved, 0).Background);
        Assert.Equal("#38bdf8", CalendarTonePalette.Tone(CalendarExportState.Occupied, 0).Background);
    }

    private static CalendarHtmlExportResult BuildSample()
        => CalendarHtmlExportBuilder.Build(SampleRequest());

    private static CalendarHtmlExportRequest SampleRequest()
        => new(
            2026,
            6,
            "Hotel Belvedere",
            ["A"],
            [new CalendarExportRoom("r1", "101", "A")],
            [
                Reserved("res-1", "c1", "r1", "2026-06-02", "2026-06-05"),
                new CalendarExportBooking("stay-1", "c2", "r1", new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 12), new DateOnly(2026, 6, 10))
            ],
            [
                new CalendarExportGuest("c1", "Doe", "Jane"),
                new CalendarExportGuest("c2", "Smith", "Bob")
            ],
            "en");

    private static CalendarExportBooking Reserved(string id, string clientId, string roomId, string arrival, string departure)
        => new(id, clientId, roomId, DateOnly.Parse(arrival, CultureInfo.InvariantCulture), DateOnly.Parse(departure, CultureInfo.InvariantCulture), null);

    private static List<string> ReservationBackgrounds(string html)
        => Regex.Matches(html, "colspan=\"\\d+\" style=\"[^\"]*background-color:(#[0-9a-fA-F]{6})", RegexOptions.CultureInvariant)
            .Select(match => match.Groups[1].Value)
            .ToList();
}
