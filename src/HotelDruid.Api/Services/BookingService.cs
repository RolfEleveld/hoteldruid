using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// One path for every booking write. Desk saves refuse a room that is already taken.
/// Imports and replication keep history, assign confirmation numbers, and report overlaps.
/// The running <see cref="BookingStorageModel.ConfirmationNumber"/> is shown as the Base58 XXX-XXX code.
/// </summary>
public sealed class BookingService
{
    public const string Collection = "bookings";
    public const string SequenceCollection = "booking_confirmation_seq";
    public const string SequenceKey = "next";
    public const string OverlapError = "That room is not free for those nights.";

    private readonly IKeyValueStore _store;
    private readonly ILogger<BookingService>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BookingService(IKeyValueStore store, ILogger<BookingService>? logger = null)
    {
        _store = store;
        _logger = logger;
    }

    public static bool Occupies(BookingStorageModel booking)
    {
        if (booking.DeletedAt.HasValue)
            return false;
        if (string.IsNullOrWhiteSpace(booking.RoomId))
            return false;
        if (Closed(booking.Status) || IsNoShowStatus(booking.Status))
            return false;
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
        return arrival is not null && departure is not null;
    }

    public static bool Overlaps(DateOnly leftArrival, DateOnly leftDeparture, DateOnly rightArrival, DateOnly rightDeparture)
        => leftArrival < rightDeparture && rightArrival < leftDeparture;

    public static bool Closed(string? status) =>
        status is not null && (
            status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)
            || status.Equals("Void", StringComparison.OrdinalIgnoreCase)
            || status.Equals("Deleted", StringComparison.OrdinalIgnoreCase));

    public static bool IsIncoming(string? status)
        => string.IsNullOrWhiteSpace(status) || status.Equals("Incoming", StringComparison.OrdinalIgnoreCase);

    public static bool IsOutsideSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;
        return !source.Equals("desk", StringComparison.OrdinalIgnoreCase)
            && !source.Equals("phone", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> RoomTakenAsync(string roomId, DateOnly from, DateOnly to, string? exceptId)
    {
        foreach (var (id, booking) in await ListBookingsAsync())
        {
            if (!string.IsNullOrWhiteSpace(exceptId) && string.Equals(id, exceptId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Occupies(booking) || !string.Equals(booking.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
                continue;
            var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
            var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
            if (arrival is null || departure is null)
                continue;
            if (Overlaps(arrival.Value, departure.Value, from, to))
                return true;
        }

        return false;
    }

    public async Task<(string Id, BookingStorageModel Booking)> CreateAsync(
        string key,
        BookingStorageModel booking,
        bool refuseOverlap,
        bool indexByDocumentId = false)
    {
        await _gate.WaitAsync();
        try
        {
            await BackfillUnlockedAsync();
            if (refuseOverlap)
                await RefuseIfTakenUnlockedAsync(booking, exceptId: null);
            await AssignNumberUnlockedAsync(booking, keepExisting: booking.ConfirmationNumber is > 0);
            booking.EntryTime ??= DateTime.UtcNow;
            var id = await _store.CreateAsync(Collection, key, booking, indexByDocumentId);
            return (id, booking);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(string id, BookingStorageModel booking, bool refuseOverlap)
    {
        await _gate.WaitAsync();
        try
        {
            await BackfillUnlockedAsync();
            if (refuseOverlap)
                await RefuseIfTakenUnlockedAsync(booking, id);
            await AssignNumberUnlockedAsync(booking, keepExisting: booking.ConfirmationNumber is > 0);
            await _store.UpdateAsync(Collection, id, booking);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string id)
        => await _store.DeleteAsync(Collection, id);

    public async Task<(string Id, BookingStorageModel Booking)> ImportAsync(
        string? logicalKey,
        BookingStorageModel booking,
        bool indexByDocumentId = false)
    {
        await _gate.WaitAsync();
        try
        {
            await BackfillUnlockedAsync();
            await AssignNumberUnlockedAsync(booking, keepExisting: booking.ConfirmationNumber is > 0);
            booking.EntryTime ??= DateTime.UtcNow;
            string id;
            if (string.IsNullOrWhiteSpace(logicalKey))
            {
                id = await _store.CreateAsync(Collection, Guid.NewGuid().ToString("N"), booking, indexByDocumentId: true);
            }
            else
            {
                try
                {
                    id = await _store.CreateAsync(Collection, logicalKey, booking, indexByDocumentId);
                }
                catch (InvalidOperationException)
                {
                    var index = await _store.GetIndexAsync(Collection);
                    if (!index.TryGetValue(logicalKey, out var existingId))
                        throw;
                    var existing = await _store.GetAsync<BookingStorageModel>(Collection, existingId);
                    if (existing?.ConfirmationNumber is > 0 && booking.ConfirmationNumber is null or 0)
                        booking.ConfirmationNumber = existing.ConfirmationNumber;
                    await AssignNumberUnlockedAsync(booking, keepExisting: booking.ConfirmationNumber is > 0);
                    await _store.UpdateAsync(Collection, existingId, booking);
                    id = existingId;
                }
            }

            await ReportOverlapUnlockedAsync(id, booking);
            return (id, booking);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RememberReplicatedAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            var booking = await _store.GetAsync<BookingStorageModel>(Collection, id);
            if (booking is null)
                return;
            await BackfillUnlockedAsync();
            var before = booking.ConfirmationNumber;
            await AssignNumberUnlockedAsync(booking, keepExisting: booking.ConfirmationNumber is > 0);
            if (booking.ConfirmationNumber != before)
                await _store.UpdateAsync(Collection, id, booking);
            await ReportOverlapUnlockedAsync(id, booking);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AssignMissingNumbersAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await BackfillUnlockedAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A confirmation code is accepted only together with the booking's arrival and departure dates.
    /// Both dates must match. A wrong date, a missing date, or an unknown code finds nothing.
    /// </summary>
    public async Task<(string Id, BookingStorageModel Booking)?> FindByCodeAndDatesAsync(
        string? code,
        DateOnly arrival,
        DateOnly departure)
    {
        if (!HotelDruid.Shared.ConfirmationCode.TryDecode(code, out var number))
            return null;

        await AssignMissingNumbersAsync();
        foreach (var (id, booking) in await ListBookingsAsync())
        {
            if (booking.DeletedAt.HasValue)
                continue;
            if (booking.ConfirmationNumber != number)
                continue;
            if (booking.ArrivalDate != arrival || booking.DepartureDate != departure)
                return null;
            return (id, booking);
        }

        return null;
    }

    public async Task<IReadOnlyList<string>> FindOverlapsAsync()
    {
        var rows = await ListBookingsAsync();
        var overlaps = new List<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            var (leftId, left) = rows[i];
            if (!Occupies(left))
                continue;
            var leftArrival = left.ArrivalDate ?? left.ActualArrivalDate;
            var leftDeparture = left.DepartureDate ?? left.ActualDepartureDate;
            if (leftArrival is null || leftDeparture is null)
                continue;
            for (var j = i + 1; j < rows.Count; j++)
            {
                var (rightId, right) = rows[j];
                if (!Occupies(right) || !string.Equals(left.RoomId, right.RoomId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var rightArrival = right.ArrivalDate ?? right.ActualArrivalDate;
                var rightDeparture = right.DepartureDate ?? right.ActualDepartureDate;
                if (rightArrival is null || rightDeparture is null)
                    continue;
                if (Overlaps(leftArrival.Value, leftDeparture.Value, rightArrival.Value, rightDeparture.Value))
                    overlaps.Add($"{leftId}/{rightId}");
            }
        }

        return overlaps;
    }

    public async Task<(BookingStorageModel? Booking, string? Error, int Status)> ConfirmAsync(string id, string? roomId = null)
    {
        var booking = await _store.GetAsync<BookingStorageModel>(Collection, id);
        if (booking is null)
            return (null, "missing", 404);
        if (!IsIncoming(booking.Status))
            return (booking, null, 200);
        if (!string.IsNullOrWhiteSpace(roomId))
            booking.RoomId = roomId;
        if (string.IsNullOrWhiteSpace(booking.RoomId))
            return (booking, "The booking needs a room before it can be confirmed.", 409);
        try
        {
            booking.Status = "Confirmed";
            await SaveAsync(id, booking, refuseOverlap: true);
            return (booking, null, 200);
        }
        catch (BookingOverlapException ex)
        {
            booking.Status = "Incoming";
            return (booking, ex.Message, 409);
        }
    }

    public async Task<(int Confirmed, string? Error, int Status)> ConfirmGroupAsync(string code)
    {
        var members = new List<(string Id, BookingStorageModel Booking)>();
        foreach (var (id, booking) in await ListBookingsAsync())
        {
            if (booking.DeletedAt.HasValue || Closed(booking.Status))
                continue;
            if (string.IsNullOrWhiteSpace(booking.GroupCode) || !booking.GroupCode.Equals(code, StringComparison.OrdinalIgnoreCase))
                continue;
            members.Add((id, booking));
        }

        if (members.Count == 0)
            return (0, "No bookings in this group", 404);
        if (members.Any(member => string.IsNullOrWhiteSpace(member.Booking.RoomId)))
            return (0, "Every room in the group must be assigned before the group is confirmed.", 409);

        foreach (var (id, booking) in members)
        {
            if (!IsIncoming(booking.Status))
                continue;
            if (booking.ArrivalDate is null || booking.DepartureDate is null)
                return (0, OverlapError, 409);
            if (await RoomTakenAsync(booking.RoomId!, booking.ArrivalDate.Value, booking.DepartureDate.Value, id))
                return (0, OverlapError, 409);
        }

        var confirmed = 0;
        foreach (var (id, booking) in members)
        {
            if (!IsIncoming(booking.Status))
                continue;
            booking.Status = "Confirmed";
            await SaveAsync(id, booking, refuseOverlap: true);
            confirmed++;
        }

        return (members.Count, null, 200);
    }

    private async Task RefuseIfTakenUnlockedAsync(BookingStorageModel booking, string? exceptId)
    {
        if (!Occupies(booking))
            return;
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
        if (arrival is null || departure is null || string.IsNullOrWhiteSpace(booking.RoomId))
            return;
        if (await RoomTakenUnlockedAsync(booking.RoomId, arrival.Value, departure.Value, exceptId))
            throw new BookingOverlapException(OverlapError);
    }

    private async Task<bool> RoomTakenUnlockedAsync(string roomId, DateOnly from, DateOnly to, string? exceptId)
    {
        foreach (var (id, booking) in await ListBookingsAsync())
        {
            if (!string.IsNullOrWhiteSpace(exceptId) && string.Equals(id, exceptId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Occupies(booking) || !string.Equals(booking.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
                continue;
            var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
            var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
            if (arrival is null || departure is null)
                continue;
            if (Overlaps(arrival.Value, departure.Value, from, to))
                return true;
        }

        return false;
    }

    private async Task ReportOverlapUnlockedAsync(string id, BookingStorageModel booking)
    {
        if (!Occupies(booking))
            return;
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
        if (arrival is null || departure is null || string.IsNullOrWhiteSpace(booking.RoomId))
            return;
        if (!await RoomTakenUnlockedAsync(booking.RoomId, arrival.Value, departure.Value, id))
            return;
        _logger?.LogWarning("Imported or replicated booking {BookingId} overlaps another stay in room {RoomId}.", id, booking.RoomId);
    }

    private async Task BackfillUnlockedAsync()
    {
        var missing = new List<(string Id, BookingStorageModel Booking)>();
        long high = 0;
        foreach (var (id, booking) in await ListBookingsAsync())
        {
            if (booking.ConfirmationNumber is > 0)
            {
                if (booking.ConfirmationNumber.Value > high)
                    high = booking.ConfirmationNumber.Value;
                continue;
            }

            missing.Add((id, booking));
        }

        if (missing.Count == 0)
        {
            await EnsureNextUnlockedAsync(high + 1);
            return;
        }

        missing.Sort((left, right) =>
        {
            var leftTime = left.Booking.EntryTime ?? left.Booking.ArrivalDate?.ToDateTime(TimeOnly.MinValue) ?? DateTime.MinValue;
            var rightTime = right.Booking.EntryTime ?? right.Booking.ArrivalDate?.ToDateTime(TimeOnly.MinValue) ?? DateTime.MinValue;
            var compared = leftTime.CompareTo(rightTime);
            return compared != 0 ? compared : string.Compare(left.Id, right.Id, StringComparison.Ordinal);
        });

        var next = Math.Max(high + 1, await ReadNextUnlockedAsync());
        foreach (var (id, booking) in missing)
        {
            booking.ConfirmationNumber = next++;
            await _store.UpdateAsync(Collection, id, booking);
        }

        await WriteNextUnlockedAsync(next);
    }

    private async Task AssignNumberUnlockedAsync(BookingStorageModel booking, bool keepExisting)
    {
        if (keepExisting && booking.ConfirmationNumber is > 0)
        {
            var next = await ReadNextUnlockedAsync();
            if (booking.ConfirmationNumber.Value >= next)
                await WriteNextUnlockedAsync(booking.ConfirmationNumber.Value + 1);
            return;
        }

        var assigned = await ReadNextUnlockedAsync();
        booking.ConfirmationNumber = assigned;
        await WriteNextUnlockedAsync(assigned + 1);
    }

    private async Task EnsureNextUnlockedAsync(long minimum)
    {
        var next = await ReadNextUnlockedAsync();
        if (next < minimum)
            await WriteNextUnlockedAsync(minimum);
    }

    private async Task<long> ReadNextUnlockedAsync()
    {
        var index = await _store.GetIndexAsync(SequenceCollection);
        if (!index.TryGetValue(SequenceKey, out var id))
            return 1;
        var stored = await _store.GetAsync<ConfirmationSequenceStorage>(SequenceCollection, id);
        return stored is null || stored.Next < 1 ? 1 : stored.Next;
    }

    private async Task WriteNextUnlockedAsync(long next)
    {
        var stored = new ConfirmationSequenceStorage { Next = next < 1 ? 1 : next };
        var index = await _store.GetIndexAsync(SequenceCollection);
        if (!index.TryGetValue(SequenceKey, out var id))
            await _store.CreateAsync(SequenceCollection, SequenceKey, stored);
        else
            await _store.UpdateAsync(SequenceCollection, id, stored);
    }

    private async Task<List<(string Id, BookingStorageModel Booking)>> ListBookingsAsync()
    {
        var rows = new List<(string, BookingStorageModel)>();
        foreach (var id in (await _store.GetIndexAsync(Collection)).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await _store.GetAsync<BookingStorageModel>(Collection, id);
            if (booking is not null)
                rows.Add((id, booking));
        }

        return rows;
    }

    public static bool IsNoShowStatus(string? status)
        => status is not null && (
            status.Equals("NoShow", StringComparison.OrdinalIgnoreCase)
            || status.Equals("no-show", StringComparison.OrdinalIgnoreCase)
            || status.Equals("noshow", StringComparison.OrdinalIgnoreCase));
}

public sealed class ConfirmationSequenceStorage
{
    public long Next { get; set; } = 1;
}

public sealed class BookingOverlapException : InvalidOperationException
{
    public BookingOverlapException(string message) : base(message)
    {
    }
}
