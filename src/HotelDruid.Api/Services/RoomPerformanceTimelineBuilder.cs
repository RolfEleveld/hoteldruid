using System.Globalization;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public static class RoomPerformanceTimelineBuilder
{
    public static async Task<RoomPerformanceTimelineDto> BuildAsync(
        IKeyValueStore store,
        ILedgerRepository ledger,
        ITariffContributionService contribution,
        DateOnly? from,
        DateOnly? to,
        IReadOnlyList<string>? roomIds,
        string? building,
        string? floor,
        string? granularity,
        bool includeFinancials)
    {
        var config = await FirstAsync<SystemConfiguration>(store, "system_configuration");
        var settings = config?.Settings ?? new Dictionary<string, string>();
        var rooms = await RoomsAsync(store);
        var bookings = await BookingsAsync(store);
        var lines = await ledger.ReadAllAsync();

        var (periodFrom, periodTo) = DefaultPeriod(settings, bookings, config?.TimeZoneId);
        var start = from ?? periodFrom;
        var end = to ?? periodTo;
        if (end <= start)
            end = start.AddDays(1);

        var grain = NormalizeGranularity(granularity, start, end);
        var buildings = rooms.Select(r => r.HouseNumber).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
        var floors = rooms.Select(r => r.FloorNumber).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();

        var filtered = rooms
            .Where(room => string.IsNullOrWhiteSpace(building) || string.Equals(room.HouseNumber, building, StringComparison.OrdinalIgnoreCase))
            .Where(room => string.IsNullOrWhiteSpace(floor) || string.Equals(room.FloorNumber, floor, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var selectedIds = roomIds is { Count: > 0 }
            ? new HashSet<string>(roomIds, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(filtered.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        var selected = filtered.Where(room => selectedIds.Contains(room.Id)).ToList();
        if (selected.Count == 0)
            selected = filtered;

        var stayRevenue = StayRevenue(lines, bookings);
        var nights = ClassifyNights(filtered, bookings, stayRevenue, start, end);

        Dictionary<string, TariffContributionBreakdownDto>? stayDb = null;
        if (includeFinancials)
        {
            var occupying = bookings
                .Where(b => BookingService.Occupies(b.Doc) && !IsMaintenance(b.Doc.Status) && !string.IsNullOrWhiteSpace(b.Doc.RoomId))
                .Select(b => (b.Id, b.Doc))
                .ToList();
            stayDb = new Dictionary<string, TariffContributionBreakdownDto>(
                await contribution.ContributionsForStaysAsync(occupying),
                StringComparer.OrdinalIgnoreCase);
            SpreadContribution(nights, bookings, stayDb);
        }

        var roomRows = filtered
            .OrderBy(room => room.HouseNumber, StringComparer.OrdinalIgnoreCase)
            .ThenBy(room => room.FloorNumber, StringComparer.OrdinalIgnoreCase)
            .ThenBy(room => room.Name, StringComparer.OrdinalIgnoreCase)
            .Select(room =>
            {
                var stats = Summarize(nights.Where(n => string.Equals(n.RoomId, room.Id, StringComparison.OrdinalIgnoreCase)));
                return new RoomPerformanceRoomDto(
                    room.Id, room.Name, room.HouseNumber, room.FloorNumber, room.Capacity, room.HasBeds, room.Condition,
                    stats.Occupancy, stats.Revenue);
            })
            .ToList();

        var selectedNights = nights.Where(n => selectedIds.Contains(n.RoomId) || selected.Any(r => string.Equals(r.Id, n.RoomId, StringComparison.OrdinalIgnoreCase))).ToList();
        if (selected.Count > 0)
            selectedNights = nights.Where(n => selected.Any(r => string.Equals(r.Id, n.RoomId, StringComparison.OrdinalIgnoreCase))).ToList();

        var kpis = ToKpis(Summarize(selectedNights), includeFinancials);
        var buckets = BuildBuckets(selectedNights, start, end, grain, includeFinancials);
        var comparison = selected
            .OrderBy(room => room.Name, StringComparer.OrdinalIgnoreCase)
            .Select(room =>
            {
                var stats = Summarize(selectedNights.Where(n => string.Equals(n.RoomId, room.Id, StringComparison.OrdinalIgnoreCase)));
                return new RoomPerformanceComparisonDto(
                    room.Id, room.Name, room.HouseNumber, room.FloorNumber,
                    stats.Occupied, stats.Maintenance, stats.Renovation, stats.Issue, stats.Vacant,
                    stats.Revenue, stats.Occupancy, stats.Adr, stats.RevPar,
                    includeFinancials ? stats.DbI : null,
                    includeFinancials ? stats.DbII : null);
            })
            .ToList();

        var stays = BuildStays(selected, bookings, stayRevenue, stayDb, start, end, includeFinancials);

        return new RoomPerformanceTimelineDto(
            start, end, grain, includeFinancials, buildings, floors, roomRows, kpis, buckets, comparison, stays);
    }

    private static List<NightCell> ClassifyNights(
        List<RoomInfo> rooms,
        List<(string Id, BookingStorageModel Doc)> bookings,
        Dictionary<string, decimal> stayRevenue,
        DateOnly start,
        DateOnly end)
    {
        var cells = new List<NightCell>();
        var byRoom = bookings
            .Where(b => BookingService.Occupies(b.Doc) && !string.IsNullOrWhiteSpace(b.Doc.RoomId))
            .GroupBy(b => b.Doc.RoomId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var room in rooms)
        {
            byRoom.TryGetValue(room.Id, out var roomBookings);
            roomBookings ??= [];
            for (var day = start; day < end; day = day.AddDays(1))
            {
                var covering = roomBookings.Where(b => Covers(b.Doc, day)).ToList();
                var guest = covering.FirstOrDefault(b => !IsMaintenance(b.Doc.Status));
                if (!string.IsNullOrWhiteSpace(guest.Id))
                {
                    var nights = StayNights(guest.Doc);
                    var nightly = nights <= 0 ? 0 : stayRevenue.GetValueOrDefault(guest.Id) / nights;
                    cells.Add(new NightCell(room.Id, day, "Occupied", guest.Id, nightly, 0, 0));
                    continue;
                }

                var closure = covering.FirstOrDefault(b => IsMaintenance(b.Doc.Status));
                if (!string.IsNullOrWhiteSpace(closure.Id))
                {
                    var kind = ClosureCategories.Normalize(closure.Doc.ClosureCategory);
                    cells.Add(new NightCell(room.Id, day, kind, closure.Id, 0, 0, 0));
                    continue;
                }

                cells.Add(new NightCell(room.Id, day, "Vacant", null, 0, 0, 0));
            }
        }

        return cells;
    }

    private static void SpreadContribution(
        List<NightCell> nights,
        List<(string Id, BookingStorageModel Doc)> bookings,
        Dictionary<string, TariffContributionBreakdownDto> stayDb)
    {
        var byId = bookings.ToDictionary(b => b.Id, b => b.Doc, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < nights.Count; i++)
        {
            var cell = nights[i];
            if (!string.Equals(cell.Kind, "Occupied", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cell.BookingId))
                continue;
            if (!stayDb.TryGetValue(cell.BookingId, out var breakdown))
                continue;
            if (!byId.TryGetValue(cell.BookingId, out var booking))
                continue;
            var stayNights = StayNights(booking);
            if (stayNights <= 0)
                continue;
            nights[i] = cell with
            {
                DbI = breakdown.DbIPerStay / stayNights,
                DbII = breakdown.DbIIPerStay / stayNights
            };
        }
    }

    private static List<RoomPerformanceStayDto> BuildStays(
        List<RoomInfo> selected,
        List<(string Id, BookingStorageModel Doc)> bookings,
        Dictionary<string, decimal> stayRevenue,
        Dictionary<string, TariffContributionBreakdownDto>? stayDb,
        DateOnly start,
        DateOnly end,
        bool includeFinancials)
    {
        var names = selected.ToDictionary(r => r.Id, r => r.Name, StringComparer.OrdinalIgnoreCase);
        var rows = new List<RoomPerformanceStayDto>();
        foreach (var booking in bookings)
        {
            if (!BookingService.Occupies(booking.Doc) || string.IsNullOrWhiteSpace(booking.Doc.RoomId))
                continue;
            if (!names.ContainsKey(booking.Doc.RoomId))
                continue;
            var arrival = booking.Doc.ArrivalDate ?? booking.Doc.ActualArrivalDate;
            var departure = booking.Doc.DepartureDate ?? booking.Doc.ActualDepartureDate;
            if (arrival is null || departure is null)
                continue;
            if (departure.Value <= start || arrival.Value >= end)
                continue;

            var maintenance = IsMaintenance(booking.Doc.Status);
            var kind = maintenance ? ClosureCategories.Normalize(booking.Doc.ClosureCategory) : "Occupied";
            decimal? dbI = null, dbII = null;
            var missingTariff = false;
            if (!maintenance)
            {
                missingTariff = string.IsNullOrWhiteSpace(booking.Doc.TariffId) || stayDb is null || !stayDb.ContainsKey(booking.Id);
                if (includeFinancials && stayDb is not null && stayDb.TryGetValue(booking.Id, out var breakdown))
                {
                    dbI = breakdown.DbIPerStay;
                    dbII = breakdown.DbIIPerStay;
                    missingTariff = false;
                }
                else if (!includeFinancials)
                {
                    missingTariff = string.IsNullOrWhiteSpace(booking.Doc.TariffId);
                }
            }

            rows.Add(new RoomPerformanceStayDto(
                booking.Id,
                booking.Doc.RoomId,
                names[booking.Doc.RoomId],
                arrival.Value,
                departure.Value,
                kind,
                booking.Doc.Status,
                maintenance ? ClosureCategories.Normalize(booking.Doc.ClosureCategory) : null,
                booking.Doc.Notes,
                maintenance ? 0 : stayRevenue.GetValueOrDefault(booking.Id),
                dbI,
                dbII,
                missingTariff && includeFinancials));
        }

        return rows
            .OrderBy(row => row.Arrival)
            .ThenBy(row => row.RoomName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<RoomPerformanceBucketDto> BuildBuckets(
        List<NightCell> nights,
        DateOnly start,
        DateOnly end,
        string grain,
        bool includeFinancials)
    {
        var buckets = new List<RoomPerformanceBucketDto>();
        foreach (var (bucketStart, bucketEnd, label) in EnumerateBuckets(start, end, grain))
        {
            var slice = nights.Where(n => n.Day >= bucketStart && n.Day < bucketEnd);
            var stats = Summarize(slice);
            buckets.Add(new RoomPerformanceBucketDto(
                bucketStart, bucketEnd, label,
                stats.Occupied, stats.Maintenance, stats.Renovation, stats.Issue, stats.Vacant,
                stats.Revenue, stats.Occupancy,
                includeFinancials ? stats.DbI : null,
                includeFinancials ? stats.DbII : null));
        }

        return buckets;
    }

    private static IEnumerable<(DateOnly Start, DateOnly End, string Label)> EnumerateBuckets(DateOnly start, DateOnly end, string grain)
    {
        if (string.Equals(grain, "day", StringComparison.OrdinalIgnoreCase))
        {
            for (var day = start; day < end; day = day.AddDays(1))
                yield return (day, day.AddDays(1), day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            yield break;
        }

        if (string.Equals(grain, "week", StringComparison.OrdinalIgnoreCase))
        {
            var cursor = start;
            while (cursor < end)
            {
                var weekStart = cursor;
                var daysFromMonday = ((int)cursor.DayOfWeek + 6) % 7;
                var weekEnd = cursor.AddDays(7 - daysFromMonday);
                if (weekEnd > end)
                    weekEnd = end;
                yield return (weekStart, weekEnd, weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                cursor = weekEnd;
            }

            yield break;
        }

        var month = new DateOnly(start.Year, start.Month, 1);
        while (month < end)
        {
            var bucketStart = month < start ? start : month;
            var next = month.AddMonths(1);
            var bucketEnd = next > end ? end : next;
            yield return (bucketStart, bucketEnd, month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            month = next;
        }
    }

    private static WindowStats Summarize(IEnumerable<NightCell> nights)
    {
        var occupied = 0;
        var maintenance = 0;
        var renovation = 0;
        var issue = 0;
        var vacant = 0;
        decimal revenue = 0, dbI = 0, dbII = 0;
        foreach (var night in nights)
        {
            switch (night.Kind)
            {
                case "Occupied":
                    occupied++;
                    revenue += night.Revenue;
                    dbI += night.DbI;
                    dbII += night.DbII;
                    break;
                case "Renovation":
                    renovation++;
                    break;
                case "Issue":
                    issue++;
                    break;
                case "Maintenance":
                    maintenance++;
                    break;
                default:
                    vacant++;
                    break;
            }
        }

        var closed = maintenance + renovation + issue;
        var sellable = occupied + vacant;
        var occupancy = Rate(occupied, sellable);
        return new WindowStats(
            occupied, maintenance, renovation, issue, vacant, sellable,
            decimal.Round(revenue, 2, MidpointRounding.AwayFromZero),
            occupancy,
            Rate(revenue, occupied),
            Rate(revenue, sellable),
            decimal.Round(dbI, 2, MidpointRounding.AwayFromZero),
            decimal.Round(dbII, 2, MidpointRounding.AwayFromZero));
    }

    private static RoomPerformanceKpiDto ToKpis(WindowStats stats, bool includeFinancials)
    {
        decimal? margin = null;
        if (includeFinancials && stats.Revenue != 0)
            margin = decimal.Round(stats.DbI / stats.Revenue * 100m, 2, MidpointRounding.AwayFromZero);
        else if (includeFinancials)
            margin = 0;

        return new RoomPerformanceKpiDto(
            stats.Revenue, stats.Occupancy, stats.Adr, stats.RevPar,
            stats.Occupied, stats.Maintenance, stats.Renovation, stats.Issue, stats.Vacant, stats.Sellable,
            includeFinancials ? stats.DbI : null,
            includeFinancials ? stats.DbII : null,
            margin);
    }

    private static Dictionary<string, decimal> StayRevenue(
        IReadOnlyList<LedgerEntry> lines,
        List<(string Id, BookingStorageModel Doc)> bookings)
    {
        var totals = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.BookingId))
                continue;
            if (!string.Equals(line.EntryType, "booking_stay_charge", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(line.AccountGroup, "revenue", StringComparison.OrdinalIgnoreCase))
                continue;
            totals[line.BookingId] = totals.GetValueOrDefault(line.BookingId) + (line.Credit - line.Debit);
        }

        foreach (var booking in bookings)
        {
            if (totals.ContainsKey(booking.Id))
                continue;
            if (booking.Doc.TariffTotalPrice is > 0)
                totals[booking.Id] = Convert.ToDecimal(booking.Doc.TariffTotalPrice.Value);
        }

        return totals;
    }

    private static (DateOnly From, DateOnly To) DefaultPeriod(
        Dictionary<string, string> settings,
        List<(string Id, BookingStorageModel Doc)> bookings,
        string? timeZoneId)
    {
        var arrivals = bookings.Where(b => b.Doc.ArrivalDate.HasValue).Select(b => b.Doc.ArrivalDate!.Value).ToList();
        var departures = bookings.Where(b => b.Doc.DepartureDate.HasValue).Select(b => b.Doc.DepartureDate!.Value).ToList();
        var from = ParseDate(settings.GetValueOrDefault("ScenarioStart"))
            ?? (arrivals.Count == 0 ? HotelTime.Today(timeZoneId).AddDays(-30) : arrivals.Min());
        var to = ParseDate(settings.GetValueOrDefault("ScenarioEnd"))
            ?? (departures.Count == 0 ? from.AddDays(31) : departures.Max());
        if (to <= from)
            to = from.AddDays(1);
        return (from, to);
    }

    private static string NormalizeGranularity(string? granularity, DateOnly from, DateOnly to)
    {
        if (string.Equals(granularity, "day", StringComparison.OrdinalIgnoreCase)
            || string.Equals(granularity, "week", StringComparison.OrdinalIgnoreCase)
            || string.Equals(granularity, "month", StringComparison.OrdinalIgnoreCase))
            return granularity!.ToLowerInvariant();

        var days = to.DayNumber - from.DayNumber;
        if (days <= 31)
            return "day";
        if (days <= 120)
            return "week";
        return "month";
    }

    private static bool Covers(BookingStorageModel booking, DateOnly day)
    {
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
        return arrival is not null && departure is not null && day >= arrival && day < departure;
    }

    private static int StayNights(BookingStorageModel booking)
    {
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
        if (arrival is null || departure is null)
            return 0;
        return Math.Max(0, departure.Value.DayNumber - arrival.Value.DayNumber);
    }

    private static bool IsMaintenance(string? status)
        => string.Equals(status?.Trim(), "Maintenance", StringComparison.OrdinalIgnoreCase);

    private static decimal Rate(decimal numerator, decimal denominator) =>
        denominator == 0 ? 0 : decimal.Round(numerator / denominator, 4, MidpointRounding.AwayFromZero);

    private static decimal Rate(decimal numerator, int denominator) =>
        denominator == 0 ? 0 : decimal.Round(numerator / denominator, 4, MidpointRounding.AwayFromZero);

    private static DateOnly? ParseDate(string? text) =>
        DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static async Task<T?> FirstAsync<T>(IKeyValueStore store, string collection) where T : class
    {
        var index = await store.GetIndexAsync(collection);
        foreach (var (_, id) in index)
        {
            var item = await store.GetAsync<T>(collection, id);
            if (item is not null)
                return item;
        }

        return null;
    }

    private static async Task<List<RoomInfo>> RoomsAsync(IKeyValueStore store)
    {
        var index = await store.GetIndexAsync("rooms");
        var rooms = new List<RoomInfo>();
        foreach (var (name, id) in index)
        {
            var room = await store.GetAsync<RoomStorageModel>("rooms", id);
            rooms.Add(new RoomInfo(
                id,
                room?.Name ?? name,
                room?.Capacity ?? 0,
                room?.HouseNumber,
                room?.FloorNumber,
                room?.HasBeds,
                room?.Condition));
        }

        return rooms;
    }

    private static async Task<List<(string Id, BookingStorageModel Doc)>> BookingsAsync(IKeyValueStore store)
    {
        var index = await store.GetIndexAsync("bookings");
        var rows = new List<(string Id, BookingStorageModel Doc)>();
        foreach (var (_, id) in index)
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null)
                continue;
            rows.Add((id, booking));
        }

        return rows;
    }

    private sealed record RoomInfo(string Id, string Name, int Capacity, string? HouseNumber, string? FloorNumber, string? HasBeds, string? Condition);
    private readonly record struct NightCell(string RoomId, DateOnly Day, string Kind, string? BookingId, decimal Revenue, decimal DbI, decimal DbII);
    private readonly record struct WindowStats(
        int Occupied, int Maintenance, int Renovation, int Issue, int Vacant, int Sellable,
        decimal Revenue, decimal Occupancy, decimal Adr, decimal RevPar, decimal DbI, decimal DbII);
}
