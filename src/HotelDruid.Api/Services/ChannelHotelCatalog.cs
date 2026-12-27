using HotelDruid.Api.Models;
using HotelDruid.Channels;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed class ChannelHotelCatalog(IKeyValueStore store) : IChannelHotelCatalog
{
    public async Task<IReadOnlyList<ChannelRoomInfo>> ListRoomsAsync()
    {
        await store.UseDocumentIdsAsIndexAsync("rooms");
        var index = await store.GetIndexAsync("rooms");
        var rooms = new List<ChannelRoomInfo>();
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var room = await store.GetAsync<RoomStorageModel>("rooms", id);
            if (room is null)
                continue;
            rooms.Add(ToRoom(id, room));
        }

        return rooms.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<ChannelRoomInfo?> GetRoomAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var room = await store.GetAsync<RoomStorageModel>("rooms", id.Trim());
        return room is null ? null : ToRoom(id.Trim(), room);
    }

    public async Task<ChannelTariffInfo?> GetTariffAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var tariff = await store.GetAsync<TariffStorageModel>("tariffs", id.Trim());
        return tariff is null ? null : ToTariff(id.Trim(), tariff);
    }

    public async Task<IReadOnlyList<ChannelTariffInfo>> ListTariffsAsync()
    {
        var index = await store.GetIndexAsync("tariffs");
        var tariffs = new List<ChannelTariffInfo>();
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var tariff = await store.GetAsync<TariffStorageModel>("tariffs", id);
            if (tariff is not null)
                tariffs.Add(ToTariff(id, tariff));
        }

        return tariffs.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<bool> TariffAssignedToRoomAsync(string tariffId, string roomId)
    {
        if (string.IsNullOrWhiteSpace(tariffId) || string.IsNullOrWhiteSpace(roomId))
            return false;

        var index = await store.GetIndexAsync("tariff_assignments");
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var assignment = await store.GetAsync<TariffAssignmentStorageModel>("tariff_assignments", id);
            if (assignment is null)
                continue;
            if (!string.Equals(assignment.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(assignment.TargetId, roomId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(assignment.TargetType)
                && !string.Equals(assignment.TargetType, "Room", StringComparison.OrdinalIgnoreCase))
                continue;
            return true;
        }

        return false;
    }

    public async Task<string> CurrencyAsync()
    {
        var config = await store.GetAsync<SystemConfiguration>("system_configuration", "system");
        if (!string.IsNullOrWhiteSpace(config?.DefaultCurrency))
            return config.DefaultCurrency.Trim();

        foreach (var id in (await store.GetIndexAsync("system_configuration")).Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var row = await store.GetAsync<SystemConfiguration>("system_configuration", id);
            if (!string.IsNullOrWhiteSpace(row?.DefaultCurrency))
                return row.DefaultCurrency.Trim();
        }

        return "EUR";
    }

    public async Task<IReadOnlyList<ChannelTariffSeason>> ListTariffSeasonsAsync()
    {
        var seasons = new List<ChannelTariffSeason>();
        foreach (var id in (await store.GetIndexAsync("tariff_seasons")).Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var season = await store.GetAsync<TariffSeasonStorageModel>("tariff_seasons", id);
            if (season is null || string.IsNullOrWhiteSpace(season.TariffId))
                continue;
            seasons.Add(new ChannelTariffSeason
            {
                TariffId = season.TariffId,
                Name = season.Name,
                StartDate = season.StartDate,
                EndDate = season.EndDate,
                AdjustmentType = string.IsNullOrWhiteSpace(season.AdjustmentType) ? "PercentageAdjustment" : season.AdjustmentType,
                Value = season.Value
            });
        }

        return seasons;
    }

    public async Task<IReadOnlyList<ChannelStayInfo>> ListOccupyingStaysAsync()
    {
        var stays = new List<ChannelStayInfo>();
        foreach (var id in (await store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null || !Occupies(booking))
                continue;
            var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
            var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
            if (arrival is null || departure is null || string.IsNullOrWhiteSpace(booking.RoomId))
                continue;
            stays.Add(new ChannelStayInfo
            {
                BookingId = id,
                RoomId = booking.RoomId,
                Arrival = arrival.Value,
                Departure = departure.Value
            });
        }

        return stays;
    }

    private static bool Occupies(BookingStorageModel booking)
    {
        if (booking.DeletedAt.HasValue)
            return false;
        if (string.IsNullOrWhiteSpace(booking.RoomId))
            return false;
        if (Closed(booking.Status) || IsNoShow(booking.Status))
            return false;
        var arrival = booking.ArrivalDate ?? booking.ActualArrivalDate;
        var departure = booking.DepartureDate ?? booking.ActualDepartureDate;
        return arrival is not null && departure is not null;
    }

    private static bool Closed(string? status) =>
        status is not null && (
            status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)
            || status.Equals("Void", StringComparison.OrdinalIgnoreCase)
            || status.Equals("Deleted", StringComparison.OrdinalIgnoreCase));

    private static bool IsNoShow(string? status)
        => status is not null && (
            status.Equals("NoShow", StringComparison.OrdinalIgnoreCase)
            || status.Equals("no-show", StringComparison.OrdinalIgnoreCase)
            || status.Equals("noshow", StringComparison.OrdinalIgnoreCase));

    private static ChannelRoomInfo ToRoom(string id, RoomStorageModel room) => new()
    {
        Id = id,
        Name = room.Name ?? id,
        Capacity = room.Capacity ?? 0,
        Condition = room.Condition
    };

    private static ChannelTariffInfo ToTariff(string id, TariffStorageModel tariff) => new()
    {
        Id = id,
        Name = tariff.Name ?? id,
        RateUnit = ChannelOfferRules.NormalizeRateUnit(tariff.RateUnit),
        IsActive = tariff.IsActive,
        PricePerNight = tariff.PricePerNight,
        PricePerPerson = tariff.PricePerPerson
    };
}
