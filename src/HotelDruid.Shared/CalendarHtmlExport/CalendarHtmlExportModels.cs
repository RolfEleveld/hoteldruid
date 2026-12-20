namespace HotelDruid.Shared.CalendarHtmlExport;

public enum CalendarExportState
{
    Reserved,
    Occupied
}

public sealed record CalendarExportRoom(
    string Id,
    string Name,
    string? HouseNumber);

public sealed record CalendarExportGuest(
    string Id,
    string? LastName,
    string? FirstName);

public sealed record CalendarExportBooking(
    string Id,
    string? ClientId,
    string? RoomId,
    DateOnly? ArrivalDate,
    DateOnly? DepartureDate,
    DateOnly? ActualArrivalDate,
    decimal? OpenDue = null,
    int? ExpectedGuestCount = null,
    int? ActualGuestCount = null,
    string? GroupName = null,
    string? Source = null);

public sealed record CalendarHtmlExportRequest(
    int Year,
    int Month,
    string HotelName,
    IReadOnlyList<string>? Buildings,
    IReadOnlyList<CalendarExportRoom> Rooms,
    IReadOnlyList<CalendarExportBooking> Bookings,
    IReadOnlyList<CalendarExportGuest> Guests,
    string Language = "en");

public sealed record CalendarHtmlExportResult(
    string Html,
    string FileName,
    int Year,
    int Month);
