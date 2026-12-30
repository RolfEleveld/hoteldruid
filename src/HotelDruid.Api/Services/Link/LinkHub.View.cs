using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services.Link;

public sealed class LinkViewState
{
    public string Fingerprint { get; set; } = "";
    public bool Ready { get; set; }
    public long Head { get; set; }
    public string Part { get; set; } = "rooms";
    public int Skip { get; set; }
}

public sealed partial class LinkHub
{
    private const int SnapshotPage = 200;
    private static readonly string[] SnapshotParts = ["rooms", "clients", "bookings"];
    private readonly SemaphoreSlim _viewGate = new(1, 1);
    private readonly object _keepCacheGate = new();
    private HashSet<string>? _keepBookings;
    private HashSet<string>? _keepRooms;
    private string _keepKey = "";
    private DateTimeOffset _keepBuilt;
    private volatile bool _phoneKeepDirty;

    public async Task NoteViewChangeAsync(LinkSettings previous, LinkSettings saved)
    {
        if (SameWindow(previous, saved))
            return;
        await _journal.ResetViewAsync();
        lock (_keepCacheGate)
            _keepBookings = null;
        _services.GetService<IListPayloadCache>()?.InvalidateTag("bookings");
        _services.GetService<IListPayloadCache>()?.InvalidateTag("rooms");
        _services.GetService<IListPayloadCache>()?.InvalidateTag("clients");
        if (saved.View == "full" && string.Equals(previous.View, "phone", StringComparison.OrdinalIgnoreCase))
            await _journal.WriteCursorAsync(0);
    }

    public async Task<LinkSnapshotPage> SnapshotAsync(IReadOnlyCollection<string> houses, string? view, string? part, int skip)
    {
        var head = await _journal.HeadAsync();
        if (!string.Equals(view, "phone", StringComparison.OrdinalIgnoreCase))
            return new LinkSnapshotPage { Head = head, Done = true };

        part = SnapshotParts.Contains(part ?? "", StringComparer.OrdinalIgnoreCase) ? part!.ToLowerInvariant() : "rooms";
        var keep = await PhoneKeepAsync(houses);
        var store = _services.GetRequiredService<IKeyValueStore>();
        List<string> ids = part switch
        {
            "clients" => (await store.GetIndexAsync("clients")).Values.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList(),
            "bookings" => keep.Bookings.OrderBy(id => id, StringComparer.Ordinal).ToList(),
            _ => keep.Rooms.OrderBy(id => id, StringComparer.Ordinal).ToList()
        };
        var chosen = ids.Skip(Math.Max(0, skip)).Take(SnapshotPage).ToList();
        var entries = new List<LinkEnvelope>();
        foreach (var id in chosen)
        {
            var entry = await SnapshotEntryAsync(store, part, id);
            if (entry is not null)
                entries.Add(entry);
        }

        return new LinkSnapshotPage
        {
            Head = head,
            Done = skip + chosen.Count >= ids.Count,
            Entries = entries
        };
    }

    public async Task<LinkKeepList> KeepAsync(IReadOnlyCollection<string> houses, string? view)
    {
        if (!string.Equals(view, "phone", StringComparison.OrdinalIgnoreCase))
            return new LinkKeepList();
        var keep = await PhoneKeepAsync(houses);
        return new LinkKeepList
        {
            BookingIds = keep.Bookings.OrderBy(id => id, StringComparer.Ordinal).ToList(),
            RoomIds = keep.Rooms.OrderBy(id => id, StringComparer.Ordinal).ToList()
        };
    }

    public async Task<List<BookingDto>> QueryBookingsAsync(
        IReadOnlyCollection<string> houses, int? year, DateOnly? from, DateOnly? to, string? clientId, string? groupCode)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var guest = string.IsNullOrWhiteSpace(clientId) ? null : clientId.Trim();
        var group = string.IsNullOrWhiteSpace(groupCode) ? null : groupCode.Trim();
        var ranged = from.HasValue && to.HasValue;
        if (ranged && to!.Value < from!.Value)
            (from, to) = (to, from);
        var prefix = !ranged && guest is null && group is null && year.HasValue ? $"{year.Value}_" : null;
        var rows = new List<BookingDto>();
        foreach (var pair in await store.GetIndexAsync("bookings"))
        {
            if (prefix is not null && !pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var booking = await store.GetAsync<BookingStorageModel>("bookings", pair.Value);
            if (booking is null || booking.DeletedAt.HasValue)
                continue;
            if (guest is not null && !string.Equals(booking.ClientId, guest, StringComparison.OrdinalIgnoreCase))
                continue;
            if (group is not null && !string.Equals(booking.GroupCode, group, StringComparison.OrdinalIgnoreCase))
                continue;
            if (ranged && !StayInRange(booking, from!.Value, to!.Value))
                continue;
            if (!await RoomListedAsync(store, booking.RoomId, houses))
                continue;
            rows.Add(ToBooking(pair.Value, booking));
        }

        return rows;
    }

    public async Task<BookingDto?> QueryBookingAsync(IReadOnlyCollection<string> houses, string id)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
        if (booking is null || booking.DeletedAt.HasValue)
            return null;
        if (!await RoomListedAsync(store, booking.RoomId, houses))
            return null;
        return ToBooking(id, booking);
    }

    public async Task<List<ClientFullDto>> QueryClientsAsync(IReadOnlyCollection<string> houses, DateOnly? from, DateOnly? to, string? lastName)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var guestIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (from.HasValue && to.HasValue)
        {
            if (to.Value < from.Value)
                (from, to) = (to, from);
            foreach (var pair in await store.GetIndexAsync("bookings"))
            {
                var booking = await store.GetAsync<BookingStorageModel>("bookings", pair.Value);
                if (booking is null || booking.DeletedAt.HasValue || string.IsNullOrWhiteSpace(booking.ClientId))
                    continue;
                if (!StayInRange(booking, from.Value, to.Value))
                    continue;
                if (!await RoomListedAsync(store, booking.RoomId, houses))
                    continue;
                guestIds.Add(booking.ClientId);
            }
        }

        var rows = new List<ClientFullDto>();
        foreach (var pair in await store.GetIndexAsync("clients"))
        {
            if (from.HasValue && to.HasValue && !guestIds.Contains(pair.Value))
                continue;
            var guest = await store.GetAsync<ClientStorageModel>("clients", pair.Value);
            if (guest is null)
                continue;
            if (!GuestMatches(guest, lastName))
                continue;
            rows.Add(ToClient(pair.Value, guest));
        }

        return rows;
    }

    public async Task<ClientFullDto?> QueryClientAsync(string id)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var guest = await store.GetAsync<ClientStorageModel>("clients", id);
        return guest is null ? null : ToClient(id, guest);
    }

    public async Task<List<ClientFullDto>?> FetchGuestsByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var body = await FetchSubscriberAsync("/api/link/query/clients?lastName=" + Uri.EscapeDataString(name.Trim()), cancellationToken);
        if (body is null)
            return null;
        var guests = JsonSerializer.Deserialize<List<ClientFullDto>>(body, LinkSettingsStore.Json) ?? new List<ClientFullDto>();
        await KeepGuestsAsync(guests);
        return guests;
    }

    public async Task<ClientFullDto?> FetchGuestByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var body = await FetchSubscriberAsync("/api/link/query/clients/" + Uri.EscapeDataString(id), cancellationToken);
        if (string.IsNullOrWhiteSpace(body))
            return null;
        var guest = JsonSerializer.Deserialize<ClientFullDto>(body, LinkSettingsStore.Json);
        if (guest is null || string.IsNullOrWhiteSpace(guest.Id))
            return null;
        await KeepGuestsAsync([guest]);
        return guest;
    }

    private async Task<string?> FetchSubscriberAsync(string path, CancellationToken cancellationToken)
    {
        var settings = await _settings.ReadAsync();
        if (!settings.Enabled || settings.Role != "subscriber")
            return null;
        try
        {
            var houses = Uri.EscapeDataString(string.Join(',', settings.Houses));
            var joiner = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            using var request = Build(settings, HttpMethod.Get, path + joiner + "houses=" + houses, null);
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _logger.LogWarning(ex, "Link subscriber {Node} could not ask the publisher for a guest", settings.NodeId);
            return null;
        }
    }

    private async Task KeepGuestsAsync(IReadOnlyList<ClientFullDto> guests)
    {
        if (guests.Count == 0)
            return;
        using var _ = LinkApply.Enter();
        var store = _services.GetRequiredService<IKeyValueStore>();
        foreach (var guest in guests)
        {
            if (string.IsNullOrWhiteSpace(guest.Id) || await store.ExistsAsync("clients", guest.Id))
                continue;
            var name = string.IsNullOrWhiteSpace(guest.LastName) ? guest.Id : guest.LastName.Trim();
            await store.PutAsync("clients", guest.Id, ToStorage(guest), name + "_" + guest.Id);
        }

        _services.GetService<IEndpointQueryCache>()?.InvalidateTag("clients");
    }

    public async Task<(int Status, string Body)?> TryFetchPhoneAsync(string path, CancellationToken cancellationToken = default)
    {
        var settings = await _settings.ReadAsync();
        if (!settings.Enabled || settings.Role != "subscriber" || !string.Equals(settings.View, "phone", StringComparison.OrdinalIgnoreCase))
            return null;
        var joiner = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var houses = Uri.EscapeDataString(string.Join(',', settings.Houses));
        try
        {
            using var request = Build(settings, HttpMethod.Get, path + joiner + "houses=" + houses, null);
            using var response = await _http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return ((int)response.StatusCode, body);
        }
        catch (Exception ex)
        {
            return (StatusCodes.Status503ServiceUnavailable, JsonSerializer.Serialize(new { error = ex.Message }));
        }
    }

    private async Task PreparePhoneAsync(LinkSettings settings, CancellationToken cancellationToken)
    {
        if (!string.Equals(settings.View, "phone", StringComparison.OrdinalIgnoreCase))
            return;
        await _viewGate.WaitAsync(cancellationToken);
        try
        {
            var fingerprint = Fingerprint(settings);
            var state = await _journal.ReadViewAsync();
            if (state.Ready && state.Fingerprint == fingerprint)
                return;
            if (state.Fingerprint != fingerprint)
                state = new LinkViewState { Fingerprint = fingerprint };

            var houses = Uri.EscapeDataString(string.Join(',', settings.Houses));
            while (!state.Ready)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = $"/api/link/snapshot?houses={houses}&view=phone&part={Uri.EscapeDataString(state.Part)}&skip={state.Skip}";
                var page = await GetAsync<LinkSnapshotPage>(settings, path, cancellationToken) ?? new LinkSnapshotPage { Done = true };
                if (state.Part == "rooms" && state.Skip == 0)
                    state.Head = page.Head;
                foreach (var entry in page.Entries)
                    await ApplyAsync(entry);
                Note(_received, page.Entries.Count);
                if (page.Entries.Count > 0)
                    await _journal.NoteDataAsync();
                if (page.Done || page.Entries.Count == 0)
                {
                    var index = Array.IndexOf(SnapshotParts, state.Part);
                    if (index < 0 || index + 1 >= SnapshotParts.Length)
                    {
                        var cursor = await _journal.ReadCursorAsync();
                        if (cursor < state.Head)
                            await _journal.WriteCursorAsync(state.Head);
                        state.Ready = true;
                        state.Part = "done";
                        state.Skip = 0;
                    }
                    else
                    {
                        state.Part = SnapshotParts[index + 1];
                        state.Skip = 0;
                    }
                }
                else
                {
                    state.Skip += page.Entries.Count;
                }

                await _journal.WriteViewAsync(state);
            }
        }
        finally
        {
            _viewGate.Release();
        }
    }

    private async Task TrimPhoneAsync(LinkSettings settings, CancellationToken cancellationToken)
    {
        if (!string.Equals(settings.View, "phone", StringComparison.OrdinalIgnoreCase))
            return;
        await _viewGate.WaitAsync(cancellationToken);
        try
        {
            if (_phoneKeepDirty)
            {
                lock (_keepCacheGate)
                    _keepBookings = null;
                _phoneKeepDirty = false;
            }

            var houses = Uri.EscapeDataString(string.Join(',', settings.Houses));
            var keep = await GetAsync<LinkKeepList>(settings, $"/api/link/keep?houses={houses}&view=phone", cancellationToken)
                ?? new LinkKeepList();
            var bookings = keep.BookingIds.ToHashSet(StringComparer.Ordinal);
            var rooms = keep.RoomIds.ToHashSet(StringComparer.Ordinal);
            var pending = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in await _journal.ListOutboxAsync())
            {
                if (!string.IsNullOrWhiteSpace(item.Envelope.DocumentId))
                    pending.Add(item.Envelope.DocumentId);
            }

            using var _ = LinkApply.Enter();
            var store = _services.GetRequiredService<IKeyValueStore>();
            var localBookings = (await store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal).ToList();
            foreach (var id in localBookings)
            {
                if (!bookings.Contains(id) && !pending.Contains(id))
                    await store.DeleteAsync("bookings", id);
            }

            var localRooms = (await store.GetIndexAsync("rooms")).Values.Distinct(StringComparer.Ordinal).ToList();
            foreach (var id in localRooms)
            {
                if (!rooms.Contains(id) && !pending.Contains(id))
                    await store.DeleteAsync("rooms", id);
            }

            _services.GetService<IEndpointQueryCache>()?.InvalidateTag("bookings");
            _services.GetService<IEndpointQueryCache>()?.InvalidateTag("rooms");
            _services.GetService<IListPayloadCache>()?.InvalidateTag("bookings");
            _services.GetService<IListPayloadCache>()?.InvalidateTag("rooms");
        }
        finally
        {
            _viewGate.Release();
        }
    }

    private async Task<(HashSet<string> Bookings, HashSet<string> Rooms)> PhoneKeepAsync(IReadOnlyCollection<string> houses)
    {
        var today = await HotelTodayAsync();
        var key = today.ToString("yyyy-MM-dd") + "|" + string.Join('\u001f', houses.OrderBy(house => house, StringComparer.OrdinalIgnoreCase));
        lock (_keepCacheGate)
        {
            if (_keepBookings is not null && _keepRooms is not null && _keepKey == key && DateTimeOffset.UtcNow - _keepBuilt < TimeSpan.FromSeconds(30))
                return (_keepBookings, _keepRooms);
        }

        var built = await BuildPhoneKeepAsync(houses, today);
        lock (_keepCacheGate)
        {
            _keepBookings = built.Bookings;
            _keepRooms = built.Rooms;
            _keepKey = key;
            _keepBuilt = DateTimeOffset.UtcNow;
        }

        return built;
    }

    private async Task<(HashSet<string> Bookings, HashSet<string> Rooms)> BuildPhoneKeepAsync(IReadOnlyCollection<string> houses, DateOnly today)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var rooms = new HashSet<string>(StringComparer.Ordinal);
        var roomIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in (await store.GetIndexAsync("rooms")).Values.Distinct(StringComparer.Ordinal))
        {
            var room = await store.GetAsync<RoomStorageModel>("rooms", id);
            if (room is null || !HouseListed(room.HouseNumber, houses))
                continue;
            rooms.Add(id);
            roomIds.Add(id);
        }

        var bookings = new HashSet<string>(StringComparer.Ordinal);
        var previous = new Dictionary<string, (DateOnly Departure, DateOnly Arrival, string Id)>(StringComparer.Ordinal);
        foreach (var id in (await store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null || booking.DeletedAt.HasValue || !Occupies(booking) || string.IsNullOrWhiteSpace(booking.RoomId))
                continue;
            if (!rooms.Contains(booking.RoomId))
                continue;
            if (booking.DepartureDate!.Value > today)
            {
                bookings.Add(id);
                continue;
            }

            var arrival = booking.ArrivalDate!.Value;
            var departure = booking.DepartureDate.Value;
            if (!previous.TryGetValue(booking.RoomId, out var best)
                || departure > best.Departure
                || (departure == best.Departure && arrival > best.Arrival)
                || (departure == best.Departure && arrival == best.Arrival && string.Compare(id, best.Id, StringComparison.Ordinal) > 0))
            {
                previous[booking.RoomId] = (departure, arrival, id);
            }
        }

        foreach (var best in previous.Values)
            bookings.Add(best.Id);
        return (bookings, roomIds);
    }

    private static bool PhoneVisible(LinkEnvelope entry, IReadOnlyCollection<string> houses, string? node, bool phone, HashSet<string>? kept, DateOnly today)
    {
        if (!string.IsNullOrEmpty(node) && (entry.Origin == node || entry.RefOrigin == node))
            return true;
        if (!phone)
            return Visible(entry, houses, node);
        if (entry.Kind is "log" or "ledger" || string.Equals(entry.Collection, "money_history", StringComparison.Ordinal))
            return false;
        if (string.Equals(entry.Collection, "clients", StringComparison.Ordinal))
            return true;
        if (string.Equals(entry.Collection, "rooms", StringComparison.Ordinal))
            return HouseListed(entry.House, houses);
        if (!string.Equals(entry.Collection, "bookings", StringComparison.Ordinal))
            return false;
        if (entry.Kind == "delete")
            return string.IsNullOrWhiteSpace(entry.House) || HouseListed(entry.House, houses);
        if (entry.DocumentId is not null && kept is not null && kept.Contains(entry.DocumentId))
            return true;
        return OpenStay(entry, today) && HouseListed(entry.House, houses);
    }

    private static bool OpenStay(LinkEnvelope entry, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(entry.Body))
            return false;
        var booking = JsonSerializer.Deserialize<BookingStorageModel>(entry.Body, BodyJson);
        return booking is not null && booking.DeletedAt is null && Occupies(booking) && booking.DepartureDate!.Value > today;
    }

    private static bool HouseListed(string? house, IReadOnlyCollection<string> houses)
    {
        if (houses.Count == 0)
            return true;
        return houses.Contains((house ?? "").Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private async Task<bool> RoomListedAsync(IKeyValueStore store, string? roomId, IReadOnlyCollection<string> houses)
    {
        if (houses.Count == 0)
            return true;
        if (string.IsNullOrWhiteSpace(roomId))
            return false;
        var room = await store.GetAsync<RoomStorageModel>("rooms", roomId);
        return room is not null && HouseListed(room.HouseNumber, houses);
    }

    private async Task<LinkEnvelope?> SnapshotEntryAsync(IKeyValueStore store, string part, string id)
    {
        var settings = await _settings.ReadAsync();
        if (part == "clients")
        {
            var guest = await store.GetAsync<ClientStorageModel>("clients", id);
            return guest is null ? null : Envelope(settings, "clients", id, guest, "shared", null, await IndexKeyForAsync(store, "clients", id));
        }

        if (part == "bookings")
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null)
                return null;
            var house = string.IsNullOrWhiteSpace(booking.RoomId) ? null : await HouseOfRoomAsync(booking.RoomId);
            var scope = string.IsNullOrWhiteSpace(house) ? "hotel" : "house";
            return Envelope(settings, "bookings", id, booking, scope, house, await IndexKeyForAsync(store, "bookings", id));
        }

        var room = await store.GetAsync<RoomStorageModel>("rooms", id);
        if (room is null)
            return null;
        var roomHouse = string.IsNullOrWhiteSpace(room.HouseNumber) ? null : room.HouseNumber.Trim();
        return Envelope(settings, "rooms", id, room, roomHouse is null ? "shared" : "house", roomHouse, id);
    }

    private static LinkEnvelope Envelope(LinkSettings settings, string collection, string id, object document, string scope, string? house, string? indexKey) => new()
    {
        TxId = Guid.NewGuid().ToString("N"),
        Origin = settings.NodeId,
        Kind = "upsert",
        Collection = collection,
        DocumentId = id,
        Scope = scope,
        House = house,
        Body = JsonSerializer.Serialize(document, BodyJson),
        IndexKey = indexKey,
        At = DateTimeOffset.UtcNow
    };

    private static async Task<string?> IndexKeyForAsync(IKeyValueStore store, string collection, string id)
    {
        string? chosen = null;
        foreach (var pair in await store.GetIndexAsync(collection))
        {
            if (!string.Equals(pair.Value, id, StringComparison.Ordinal) || pair.Key == "_metadata")
                continue;
            if (pair.Key.Length > 5 && char.IsDigit(pair.Key[0]) && pair.Key.Contains('_'))
                return pair.Key;
            chosen ??= pair.Key;
        }

        return chosen ?? id;
    }

    private async Task<DateOnly> HotelTodayAsync()
    {
        var configuration = _services.GetService<ISystemConfigurationStore>();
        var zone = configuration is null ? null : (await configuration.GetAsync())?.TimeZoneId;
        return HotelTime.Today(zone);
    }

    private static bool GuestMatches(ClientStorageModel guest, string? term)
    {
        if (string.IsNullOrWhiteSpace(term))
            return true;
        return Contains(guest.LastName, term) || Contains(guest.FirstName, term)
            || Contains(guest.Email, term) || Contains(guest.Phone, term);
    }

    private static bool Contains(string? value, string term)
        => value is not null && value.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static ClientStorageModel ToStorage(ClientFullDto guest) => new()
    {
        LastName = guest.LastName,
        FirstName = guest.FirstName,
        Nickname = guest.Nickname,
        Gender = guest.Gender,
        Title = guest.Title,
        Language = guest.Language,
        DateOfBirth = guest.DateOfBirth,
        BirthCity = guest.BirthCity,
        BirthRegion = guest.BirthRegion,
        BirthNation = guest.BirthNation,
        DocumentNumber = guest.DocumentNumber,
        DocumentExpiry = guest.DocumentExpiry,
        DocumentType = guest.DocumentType,
        DocumentCity = guest.DocumentCity,
        DocumentRegion = guest.DocumentRegion,
        DocumentNation = guest.DocumentNation,
        Nationality = guest.Nationality,
        Nation = guest.Nation,
        Region = guest.Region,
        City = guest.City,
        Street = guest.Street,
        StreetNumber = guest.StreetNumber,
        PostalCode = guest.PostalCode,
        Phones = guest.Phones,
        Emails = guest.Emails,
        Phone = guest.Phone,
        Phone2 = guest.Phone2,
        Phone3 = guest.Phone3,
        Email = guest.Email,
        Email2 = guest.Email2,
        Email3 = guest.Email3,
        TaxCode = guest.TaxCode,
        VatNumber = guest.VatNumber,
        CommissionPercent = guest.CommissionPercent,
        DiscountPercent = guest.DiscountPercent,
        Notes = guest.Notes,
        MaxOrderNumber = guest.MaxOrderNumber,
        CompanionIds = guest.CompanionIds,
        DocumentsSent = guest.DocumentsSent,
        SecondNationality = guest.SecondNationality,
        CreatedAt = guest.CreatedAt,
        HostCreated = guest.HostCreated,
        CreatedBy = guest.CreatedBy
    };

    private static bool StayInRange(BookingStorageModel booking, DateOnly from, DateOnly to)
    {
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        if (arrival is null)
            return booking.Year >= from.Year && booking.Year <= to.Year;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate ?? arrival.Value;
        return arrival.Value <= to && departure >= from;
    }

    private static bool SameWindow(LinkSettings previous, LinkSettings saved)
    {
        if (!string.Equals(previous.View, saved.View, StringComparison.OrdinalIgnoreCase))
            return false;
        var left = previous.Houses.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return left.Count == saved.Houses.Count && saved.Houses.All(left.Contains);
    }

    private static string Fingerprint(LinkSettings settings) =>
        settings.View + "|" + string.Join('\u001f', settings.Houses.OrderBy(house => house, StringComparer.OrdinalIgnoreCase));

    private static BookingDto ToBooking(string id, BookingStorageModel booking) => new(
        id, booking.Year, booking.ClientId, booking.RoomId, booking.ArrivalDate, booking.DepartureDate, booking.Status,
        booking.Notes, booking.ActualArrivalDate, booking.ActualGuestCount, booking.PrepaidAmount, booking.PrepaidMethod,
        booking.PrepaidReference, booking.ActualDepartureDate, booking.ExpectedGuestCount, booking.TariffId,
        booking.PreAuthReference, booking.PreAuthMethod, booking.SettlementDate, booking.DeletedAt, booking.TariffTotalPrice,
        booking.Source, booking.ExternalReference, booking.GroupCode, booking.RoomFixed, booking.ContinuedFromId,
        booking.ContinuedToId, booking.GroupName, booking.EntryTime, booking.PrintedInvoiceNumber, booking.IssuedInvoiceNumber,
        booking.GuestFileStatus, booking.GuestFileReceipt, BookerId: booking.BookerId,
        ClosureCategory: booking.ClosureCategory,
        BillingParties: booking.BillingParties?.Select(party => new BookingPartyDto(party.Role, party.ClientId, party.PayerId)).ToList(),
        BillingPayerIds: booking.BillingPayerIds,
        DefaultBillingPayerId: booking.DefaultBillingPayerId);

    private static ClientFullDto ToClient(string id, ClientStorageModel guest) => new(
        id, guest.LastName, guest.FirstName, guest.Nickname, guest.Gender, guest.Title, guest.Language,
        guest.DateOfBirth, guest.BirthCity, guest.BirthRegion, guest.BirthNation, guest.DocumentNumber, guest.DocumentExpiry,
        guest.DocumentType, guest.DocumentCity, guest.DocumentRegion, guest.DocumentNation, guest.Nationality, guest.Nation,
        guest.Region, guest.City, guest.Street, guest.StreetNumber, guest.PostalCode, guest.Phone, guest.Phone2, guest.Phone3,
        guest.Email, guest.Email2, guest.Email3, guest.TaxCode, guest.VatNumber, guest.Notes, guest.MaxOrderNumber,
        guest.CompanionIds, guest.DocumentsSent, guest.CreatedAt, guest.HostCreated, guest.CreatedBy, guest.Phones, guest.Emails,
        guest.SecondNationality, guest.CommissionPercent, guest.DiscountPercent);
}
