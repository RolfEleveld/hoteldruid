using HotelDruid.Api.Models;
using HotelDruid.Shared.CalendarHtmlExport;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public interface ICalendarHtmlExportService
{
    Task<CalendarHtmlExportResult> ExportAsync(
        int year,
        int month,
        IReadOnlyList<string>? buildings,
        string? language,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListBuildingsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Loads the selected Calendar month and writes a standalone HTML workbook.
/// </summary>
public sealed class CalendarHtmlExportService : ICalendarHtmlExportService
{
    private readonly IKeyValueStore _store;
    private readonly BookingOpenDue _openDue;
    private readonly ISystemConfigurationStore _configuration;

    public CalendarHtmlExportService(
        IKeyValueStore store,
        BookingOpenDue openDue,
        ISystemConfigurationStore configuration)
    {
        _store = store;
        _openDue = openDue;
        _configuration = configuration;
    }

    public async Task<CalendarHtmlExportResult> ExportAsync(
        int year,
        int month,
        IReadOnlyList<string>? buildings,
        string? language,
        CancellationToken cancellationToken = default)
    {
        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(month), "Month must be between 1 and 12.");
        }

        if (year is < 1 or > 9999)
        {
            throw new ArgumentOutOfRangeException(nameof(year), "Year must be between 1 and 9999.");
        }

        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var rooms = await LoadRoomsAsync();
        var bookings = await LoadBookingsAsync(monthStart, monthEnd);
        var stamped = await _openDue.StampAsync(bookings.Select(booking => new BookingDto(Id: booking.Id)).ToList());
        var dueById = stamped
            .Where(booking => !string.IsNullOrWhiteSpace(booking.Id))
            .ToDictionary(booking => booking.Id!, booking => booking.OpenDue, StringComparer.OrdinalIgnoreCase);
        var guests = await LoadGuestsAsync(bookings);
        var hotelName = await HotelNameAsync();

        var request = new CalendarHtmlExportRequest(
            year,
            month,
            hotelName,
            buildings,
            rooms,
            bookings.Select(booking => new CalendarExportBooking(
                booking.Id,
                booking.Document.ClientId,
                booking.Document.RoomId,
                booking.Document.ArrivalDate,
                booking.Document.DepartureDate,
                booking.Document.ActualArrivalDate,
                dueById.GetValueOrDefault(booking.Id),
                booking.Document.ExpectedGuestCount,
                booking.Document.ActualGuestCount,
                booking.Document.GroupName,
                booking.Document.Source)).ToList(),
            guests,
            language ?? "en");

        cancellationToken.ThrowIfCancellationRequested();
        return CalendarHtmlExportBuilder.Build(request);
    }

    public async Task<IReadOnlyList<string>> ListBuildingsAsync(CancellationToken cancellationToken = default)
    {
        var rooms = await LoadRoomsAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return CalendarHtmlExportBuilder.DistinctBuildings(rooms.Select(room => room.HouseNumber));
    }

    private async Task<string> HotelNameAsync()
    {
        SystemConfiguration? configuration = await _configuration.GetAsync();
        if (configuration?.Settings is not null
            && configuration.Settings.TryGetValue("HotelName", out var hotelName)
            && !string.IsNullOrWhiteSpace(hotelName))
        {
            return hotelName.Trim();
        }

        return "Hotel";
    }

    private async Task<List<CalendarExportRoom>> LoadRoomsAsync()
    {
        await _store.UseDocumentIdsAsIndexAsync("rooms");
        var index = await _store.GetIndexAsync("rooms");
        var rooms = new List<CalendarExportRoom>();
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var room = await _store.GetAsync<RoomStorageModel>("rooms", id);
            if (room is null)
            {
                continue;
            }

            rooms.Add(new CalendarExportRoom(id, room.Name ?? id, room.HouseNumber));
        }

        return rooms;
    }

    private async Task<List<(string Id, BookingStorageModel Document)>> LoadBookingsAsync(DateOnly from, DateOnly to)
    {
        var index = await _store.GetIndexAsync("bookings");
        var bookings = new List<(string Id, BookingStorageModel Document)>();
        foreach (var pair in index)
        {
            var booking = await _store.GetAsync<BookingStorageModel>("bookings", pair.Value);
            if (booking is null || booking.DeletedAt.HasValue)
            {
                continue;
            }

            if (!StayOverlapsRange(booking, from, to))
            {
                continue;
            }

            bookings.Add((pair.Value, booking));
        }

        return bookings;
    }

    private async Task<List<CalendarExportGuest>> LoadGuestsAsync(IReadOnlyList<(string Id, BookingStorageModel Document)> bookings)
    {
        var guests = new List<CalendarExportGuest>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var booking in bookings)
        {
            var clientId = booking.Document.ClientId;
            if (string.IsNullOrWhiteSpace(clientId) || !seen.Add(clientId))
            {
                continue;
            }

            var client = await _store.GetAsync<ClientStorageModel>("clients", clientId);
            guests.Add(new CalendarExportGuest(clientId, client?.LastName, client?.FirstName));
        }

        return guests;
    }

    private static bool StayOverlapsRange(BookingStorageModel booking, DateOnly from, DateOnly to)
    {
        var arrival = booking.ActualArrivalDate ?? booking.ArrivalDate;
        if (arrival is null)
        {
            return booking.Year >= from.Year && booking.Year <= to.Year;
        }

        var departure = booking.DepartureDate ?? booking.ActualDepartureDate ?? arrival.Value;
        return arrival.Value <= to && departure >= from;
    }
}
