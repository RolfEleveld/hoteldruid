using System.Globalization;
using System.Text;

namespace HotelDruid.Shared.CalendarHtmlExport;

/// <summary>
/// Builds a standalone, Excel-friendly HTML calendar for one month.
/// Occupancy, clipping, and same-day turnover follow the desk Calendar grid.
/// </summary>
public static class CalendarHtmlExportBuilder
{
    public static CalendarHtmlExportResult Build(CalendarHtmlExportRequest request)
    {
        if (request.Month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Month must be between 1 and 12.");
        }

        if (request.Year is < 1 or > 9999)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Year must be between 1 and 9999.");
        }

        var labels = CalendarHtmlExportLabels.For(request.Language);
        var culture = CalendarHtmlExportLabels.Culture(request.Language);
        var monthStart = new DateOnly(request.Year, request.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var days = EnumerateDays(monthStart, monthEnd).ToList();
        var rooms = FilterAndSortRooms(request.Rooms, request.Buildings);
        var guests = request.Guests
            .Where(guest => !string.IsNullOrWhiteSpace(guest.Id))
            .GroupBy(guest => guest.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var visibleRoomIds = rooms.Select(room => room.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bookings = request.Bookings
            .Where(booking =>
                !string.IsNullOrWhiteSpace(booking.Id)
                && !string.IsNullOrWhiteSpace(booking.RoomId)
                && visibleRoomIds.Contains(booking.RoomId)
                && StayOverlapsMonth(booking, monthStart, monthEnd))
            .ToList();

        var paints = AssignTones(rooms, bookings, days);
        var html = Render(request, labels, culture, monthStart, days, rooms, bookings, guests, paints);
        var fileName = $"calendar-{request.Year:0000}-{request.Month:00}.html";
        return new CalendarHtmlExportResult(html, fileName, request.Year, request.Month);
    }

    public static string BuildingKey(string? houseNumber)
        => string.IsNullOrWhiteSpace(houseNumber) ? string.Empty : houseNumber.Trim();

    public static IReadOnlyList<string> DistinctBuildings(IEnumerable<string?> houseNumbers)
        => houseNumbers
            .Select(BuildingKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(building => building, NaturalBuildingComparer.Instance)
            .ToList();

    public static bool StayOccupies(CalendarExportBooking booking, DateOnly date)
    {
        var start = StayStart(booking);
        if (!start.HasValue || !booking.DepartureDate.HasValue || string.IsNullOrWhiteSpace(booking.RoomId))
        {
            return false;
        }

        return start.Value <= date && date < booking.DepartureDate.Value;
    }

    public static CalendarExportState StateOf(CalendarExportBooking booking)
        => booking.ActualArrivalDate.HasValue ? CalendarExportState.Occupied : CalendarExportState.Reserved;

    public static string GuestDisplayName(CalendarExportGuest? guest, CalendarHtmlExportLabels labels)
    {
        if (guest is null)
        {
            return labels.UnknownGuest;
        }

        if (!string.IsNullOrWhiteSpace(guest.LastName) && !string.IsNullOrWhiteSpace(guest.FirstName))
        {
            return $"{guest.LastName}, {guest.FirstName}";
        }

        return guest.LastName ?? guest.FirstName ?? labels.UnknownGuest;
    }

    private static string Render(
        CalendarHtmlExportRequest request,
        CalendarHtmlExportLabels labels,
        CultureInfo culture,
        DateOnly monthStart,
        IReadOnlyList<DateOnly> days,
        IReadOnlyList<CalendarExportRoom> rooms,
        IReadOnlyList<CalendarExportBooking> bookings,
        IReadOnlyDictionary<string, CalendarExportGuest> guests,
        IReadOnlyDictionary<string, CalendarTone> paints)
    {
        var monthTitle = monthStart.ToString("MMMM yyyy", culture);
        var hotelName = string.IsNullOrWhiteSpace(request.HotelName) ? "Hotel" : request.HotelName.Trim();
        var buildingsLabel = FormatBuildings(request.Buildings, labels);
        var columnCount = days.Count + 1;
        var html = new StringBuilder();

        html.AppendLine("<!DOCTYPE html>");
        html.AppendLine("<html xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:x=\"urn:schemas-microsoft-com:office:excel\" xmlns=\"http://www.w3.org/TR/REC-html40\" lang=\"" + CalendarHtmlExportLabels.Normalize(request.Language) + "\">");
        html.AppendLine("<head>");
        html.AppendLine("<meta charset=\"utf-8\" />");
        html.AppendLine("<meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\" />");
        html.AppendLine("<meta name=\"ProgId\" content=\"Excel.Sheet\" />");
        html.AppendLine("<meta name=\"Generator\" content=\"HotelDruid Calendar HTML Export\" />");
        html.AppendLine("<!--[if gte mso 9]><xml>");
        html.AppendLine("<x:ExcelWorkbook><x:ExcelWorksheets><x:ExcelWorksheet>");
        html.AppendLine("<x:Name>Calendar</x:Name>");
        html.AppendLine("<x:WorksheetOptions>");
        html.AppendLine("<x:Print><x:ValidPrinterInfo /><x:PaperSizeIndex>9</x:PaperSizeIndex></x:Print>");
        html.AppendLine("<x:PageSetup><x:Layout x:Orientation=\"Landscape\" /></x:PageSetup>");
        html.AppendLine("<x:FitToPage /><x:Print><x:FitWidth>1</x:FitWidth><x:FitHeight>1</x:FitHeight></x:Print>");
        html.AppendLine("</x:WorksheetOptions></x:ExcelWorksheet></x:ExcelWorksheets></x:ExcelWorkbook>");
        html.AppendLine("</xml><![endif]-->");
        html.AppendLine("<title>" + Encode(hotelName + " · " + monthTitle) + "</title>");
        html.AppendLine("</head>");
        html.AppendLine("<body style=\"margin:16px;font-family:Calibri,Arial,sans-serif;color:#111827;background:#ffffff;\">");
        html.AppendLine("<table cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;border:1px solid " + CalendarStateColors.TableBorder + ";font-family:Calibri,Arial,sans-serif;font-size:12px;\">");

        AppendBanner(html, columnCount, hotelName, 18, true);
        AppendBanner(html, columnCount, labels.Title + " · " + monthTitle, 14, true);
        AppendBanner(html, columnCount, labels.Buildings + ": " + buildingsLabel, 12, false);

        html.Append("<tr>");
        html.Append(HeaderCell(labels.Room, CalendarStateColors.RoomHeader, "left"));
        foreach (var day in days)
        {
            html.Append(HeaderCell(day.Day.ToString(CultureInfo.InvariantCulture), WeekendBackground(day), "center"));
        }
        html.AppendLine("</tr>");

        if (rooms.Count == 0)
        {
            html.Append("<tr><td colspan=\"" + columnCount + "\" style=\"" + BaseCellStyle(CalendarStateColors.Empty, CalendarStateColors.DarkText, "left") + "\">");
            html.Append(Encode(labels.EmptyMonth));
            html.AppendLine("</td></tr>");
        }
        else
        {
            foreach (var room in rooms)
            {
                html.Append("<tr>");
                html.Append("<th scope=\"row\" style=\"" + BaseCellStyle(CalendarStateColors.RoomHeader, CalendarStateColors.DarkText, "left") + "font-weight:700;\">");
                html.Append(Encode(string.IsNullOrWhiteSpace(room.Name) ? room.Id : room.Name));
                html.Append("</th>");

                var dayIndex = 0;
                while (dayIndex < days.Count)
                {
                    var booking = BookingOn(bookings, room.Id, days[dayIndex]);
                    if (booking is null)
                    {
                        html.Append(EmptyCell(days[dayIndex]));
                        dayIndex++;
                        continue;
                    }

                    var span = 1;
                    while (dayIndex + span < days.Count
                           && BookingOn(bookings, room.Id, days[dayIndex + span])?.Id == booking.Id)
                    {
                        span++;
                    }

                    html.Append(ReservationCell(booking, span, paints, guests, labels));
                    dayIndex += span;
                }

                html.AppendLine("</tr>");
            }
        }

        html.AppendLine("</table>");
        AppendLegend(html, labels);
        html.AppendLine("</body>");
        html.AppendLine("</html>");
        return html.ToString();
    }

    private static void AppendBanner(StringBuilder html, int columnCount, string text, int fontSize, bool bold)
    {
        html.Append("<tr><td colspan=\"" + columnCount + "\" style=\"border:1px solid " + CalendarStateColors.Border + ";padding:6px 8px;background:#ffffff;color:#111827;font-size:" + fontSize + "px;text-align:left;");
        if (bold)
        {
            html.Append("font-weight:700;");
        }
        html.Append("\">");
        html.Append(Encode(text));
        html.AppendLine("</td></tr>");
    }

    private static void AppendLegend(StringBuilder html, CalendarHtmlExportLabels labels)
    {
        html.AppendLine("<table cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;margin-top:12px;font-family:Calibri,Arial,sans-serif;font-size:12px;\">");
        html.Append("<tr><td colspan=\"4\" style=\"border:1px solid " + CalendarStateColors.Border + ";padding:4px 8px;font-weight:700;background:#ffffff;\">");
        html.Append(Encode(labels.Legend));
        html.AppendLine("</td></tr>");
        html.Append("<tr>");
        html.Append(LegendSwatch(CalendarStateColors.Reserved, labels.Reserved));
        html.Append(LegendSwatch(CalendarStateColors.Occupied, labels.Occupied));
        html.AppendLine("</tr>");
        html.AppendLine("</table>");
    }

    private static string LegendSwatch(string background, string label)
    {
        var color = CalendarTonePalette.ReadableText(background);
        return "<td style=\"" + BaseCellStyle(background, color, "center") + "min-width:90px;\">" + Encode(label) + "</td>";
    }

    private static string HeaderCell(string text, string background, string align)
        => "<th style=\"" + BaseCellStyle(background, CalendarStateColors.DarkText, align) + "font-weight:700;\">" + Encode(text) + "</th>";

    private static string EmptyCell(DateOnly day)
        => "<td style=\"" + BaseCellStyle(WeekendBackground(day), CalendarStateColors.DarkText, "center") + "mso-number-format:'\\@';\">&nbsp;</td>";

    private static string ReservationCell(
        CalendarExportBooking booking,
        int span,
        IReadOnlyDictionary<string, CalendarTone> paints,
        IReadOnlyDictionary<string, CalendarExportGuest> guests,
        CalendarHtmlExportLabels labels)
    {
        var tone = paints.TryGetValue(booking.Id, out var assigned)
            ? assigned
            : CalendarTonePalette.Tone(StateOf(booking), 0);
        guests.TryGetValue(booking.ClientId ?? string.Empty, out var guest);
        var name = GuestDisplayName(guest, labels);
        var tags = FormatTags(booking, labels);
        var html = new StringBuilder();
        html.Append("<td colspan=\"" + span + "\" style=\"" + BaseCellStyle(tone.Background, tone.Color, "left") + "mso-number-format:'\\@';vertical-align:middle;\">");
        html.Append("<div style=\"font-weight:700;color:" + tone.Color + ";\">" + Encode(name) + "</div>");
        if (!string.IsNullOrWhiteSpace(tags))
        {
            html.Append("<div style=\"font-size:10px;color:" + tone.Color + ";\">" + tags + "</div>");
        }
        html.Append("</td>");
        return html.ToString();
    }

    private static string FormatTags(CalendarExportBooking booking, CalendarHtmlExportLabels labels)
    {
        var tags = new List<string>();
        if (booking.OpenDue is > 0)
        {
            tags.Add(Tag(
                "[" + string.Format(CultureInfo.InvariantCulture, labels.DueTag, booking.OpenDue.Value.ToString("0.00", CultureInfo.InvariantCulture)) + "]",
                CalendarStateColors.DueTagBackground,
                CalendarStateColors.DueTagText));
        }

        if (booking.ExpectedGuestCount is > 0
            && booking.ActualGuestCount is > 0
            && booking.ExpectedGuestCount != booking.ActualGuestCount)
        {
            tags.Add(Tag(
                "[" + string.Format(CultureInfo.InvariantCulture, labels.GuestGapTag, booking.ActualGuestCount.Value, booking.ExpectedGuestCount.Value) + "]",
                CalendarStateColors.GuestTagBackground,
                CalendarStateColors.GuestTagText));
        }

        return string.Join(" ", tags);
    }

    private static string Tag(string text, string background, string color)
        => "<span style=\"background-color:" + background + ";color:" + color + ";border:1px solid " + color + ";padding:0 4px;font-weight:700;\">" + Encode(text) + "</span>";

    private static string BaseCellStyle(string background, string color, string align)
        => "border:1px solid " + CalendarStateColors.Border + ";padding:3px 4px;background-color:" + background + ";color:" + color + ";text-align:" + align + ";font-family:Calibri,Arial,sans-serif;";

    private static string WeekendBackground(DateOnly day) => day.DayOfWeek switch
    {
        DayOfWeek.Saturday => CalendarStateColors.WeekendSaturday,
        DayOfWeek.Sunday => CalendarStateColors.WeekendSunday,
        _ => CalendarStateColors.Empty
    };

    private static Dictionary<string, CalendarTone> AssignTones(
        IReadOnlyList<CalendarExportRoom> rooms,
        IReadOnlyList<CalendarExportBooking> bookings,
        IReadOnlyList<DateOnly> days)
    {
        var paints = new Dictionary<string, CalendarTone>(StringComparer.OrdinalIgnoreCase);
        var nextIndex = new Dictionary<CalendarExportState, int>
        {
            [CalendarExportState.Reserved] = 0,
            [CalendarExportState.Occupied] = 0
        };

        foreach (var room in rooms)
        {
            string? previousBackground = null;
            string? previousBookingId = null;
            foreach (var day in days)
            {
                var booking = BookingOn(bookings, room.Id, day);
                if (booking is null)
                {
                    previousBackground = null;
                    previousBookingId = null;
                    continue;
                }

                if (string.Equals(previousBookingId, booking.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!paints.ContainsKey(booking.Id))
                {
                    var state = StateOf(booking);
                    var tone = CalendarTonePalette.Tone(state, nextIndex[state], previousBackground);
                    paints[booking.Id] = tone;
                    nextIndex[state] = nextIndex[state] + 1;
                }
                else if (!string.IsNullOrWhiteSpace(previousBackground)
                         && string.Equals(paints[booking.Id].Background, previousBackground, StringComparison.OrdinalIgnoreCase))
                {
                    var state = StateOf(booking);
                    paints[booking.Id] = CalendarTonePalette.Tone(state, nextIndex[state], previousBackground);
                    nextIndex[state] = nextIndex[state] + 1;
                }

                previousBackground = paints[booking.Id].Background;
                previousBookingId = booking.Id;
            }
        }

        return paints;
    }

    private static CalendarExportBooking? BookingOn(IReadOnlyList<CalendarExportBooking> bookings, string roomId, DateOnly date)
        => bookings
            .Where(booking => string.Equals(booking.RoomId, roomId, StringComparison.OrdinalIgnoreCase) && StayOccupies(booking, date))
            .OrderBy(booking => StayStart(booking) ?? DateOnly.MaxValue)
            .ThenBy(booking => booking.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

    private static bool StayOverlapsMonth(CalendarExportBooking booking, DateOnly monthStart, DateOnly monthEnd)
    {
        var start = StayStart(booking);
        if (!start.HasValue || !booking.DepartureDate.HasValue)
        {
            return false;
        }

        var lastNight = booking.DepartureDate.Value.AddDays(-1);
        return start.Value <= monthEnd && lastNight >= monthStart;
    }

    private static DateOnly? StayStart(CalendarExportBooking booking)
        => booking.ActualArrivalDate ?? booking.ArrivalDate;

    private static List<CalendarExportRoom> FilterAndSortRooms(
        IReadOnlyList<CalendarExportRoom> rooms,
        IReadOnlyList<string>? buildings)
    {
        IEnumerable<CalendarExportRoom> filtered = rooms.Where(room => !string.IsNullOrWhiteSpace(room.Id));
        if (buildings is not null)
        {
            var selected = buildings
                .Select(BuildingKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            filtered = filtered.Where(room => selected.Contains(BuildingKey(room.HouseNumber)));
        }

        return filtered
            .OrderBy(room => BuildingKey(room.HouseNumber), NaturalBuildingComparer.Instance)
            .ThenBy(room => RoomNumberSortValue(room.Name))
            .ThenBy(room => room.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(room => room.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string FormatBuildings(IReadOnlyList<string>? buildings, CalendarHtmlExportLabels labels)
    {
        if (buildings is null)
        {
            return labels.AllBuildings;
        }

        if (buildings.Count == 0)
        {
            return labels.AllBuildings;
        }

        return string.Join(", ", buildings.Select(building =>
            string.IsNullOrWhiteSpace(building) ? labels.DefaultBuilding : building.Trim()));
    }

    private static IEnumerable<DateOnly> EnumerateDays(DateOnly start, DateOnly end)
    {
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            yield return day;
        }
    }

    private static int RoomNumberSortValue(string? roomName)
    {
        if (string.IsNullOrWhiteSpace(roomName))
        {
            return int.MaxValue;
        }

        var digits = new string(roomName.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var parsed) ? parsed : int.MaxValue;
    }

    private static string Encode(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var encoded = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            encoded.Append(ch switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&#39;",
                _ => ch.ToString()
            });
        }

        return encoded.ToString();
    }
}

internal sealed class NaturalBuildingComparer : IComparer<string?>
{
    public static NaturalBuildingComparer Instance { get; } = new();

    public int Compare(string? left, string? right)
    {
        var leftEmpty = string.IsNullOrWhiteSpace(left);
        var rightEmpty = string.IsNullOrWhiteSpace(right);
        if (leftEmpty && rightEmpty) return 0;
        if (leftEmpty) return 1;
        if (rightEmpty) return -1;

        var leftParts = SplitNatural(left!);
        var rightParts = SplitNatural(right!);
        var maxParts = Math.Max(leftParts.Count, rightParts.Count);
        for (var index = 0; index < maxParts; index++)
        {
            if (index >= leftParts.Count) return -1;
            if (index >= rightParts.Count) return 1;

            var leftPart = leftParts[index];
            var rightPart = rightParts[index];
            var leftIsNumber = long.TryParse(leftPart, out var leftNumber);
            var rightIsNumber = long.TryParse(rightPart, out var rightNumber);
            if (leftIsNumber && rightIsNumber)
            {
                var numericCompare = leftNumber.CompareTo(rightNumber);
                if (numericCompare != 0) return numericCompare;
                var lengthCompare = leftPart.Length.CompareTo(rightPart.Length);
                if (lengthCompare != 0) return lengthCompare;
                continue;
            }

            var textCompare = StringComparer.OrdinalIgnoreCase.Compare(leftPart, rightPart);
            if (textCompare != 0) return textCompare;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left, right);
    }

    private static List<string> SplitNatural(string value)
    {
        var parts = new List<string>();
        var start = 0;
        while (start < value.Length)
        {
            var index = start;
            var digit = char.IsDigit(value[index]);
            index++;
            while (index < value.Length && char.IsDigit(value[index]) == digit)
            {
                index++;
            }

            parts.Add(value[start..index]);
            start = index;
        }

        return parts;
    }
}
