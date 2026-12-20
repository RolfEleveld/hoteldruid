namespace HotelDruid.Shared.CalendarHtmlExport;

/// <summary>
/// Base occupancy colors copied from the Calendar grid in Calendar.razor.
/// </summary>
public static class CalendarStateColors
{
    public const string Reserved = "#ffe066";
    public const string Occupied = "#38bdf8";
    public const string Arrived = "#a3e635";
    public const string Departure = "#cff4fc";
    public const string Empty = "#ffffff";
    public const string WeekendSaturday = "#eef6ff";
    public const string WeekendSunday = "#f3efff";
    public const string RoomHeader = "#f3f4f6";
    public const string Header = "#111827";
    public const string Border = "#d9dee3";
    public const string TableBorder = "#cfd6dd";
    public const string DarkText = "#111827";
    public const string LightText = "#ffffff";
    public const string DueTagBackground = "#ffedd5";
    public const string DueTagText = "#9a3412";
    public const string GuestTagBackground = "#dbeafe";
    public const string GuestTagText = "#1e3a8a";

    public static string BaseColor(CalendarExportState state) => state switch
    {
        CalendarExportState.Occupied => Occupied,
        _ => Reserved
    };
}
