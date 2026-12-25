using HotelDruid.Api.Models;
using HotelDruid.Channels;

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

    private static ChannelRoomInfo ToRoom(string id, RoomStorageModel room) => new()
    {
        Id = id,
        Name = room.Name ?? id,
        Capacity = room.Capacity ?? 0
    };

    private static ChannelTariffInfo ToTariff(string id, TariffStorageModel tariff) => new()
    {
        Id = id,
        Name = tariff.Name ?? id,
        RateUnit = ChannelOfferRules.NormalizeRateUnit(tariff.RateUnit),
        IsActive = tariff.IsActive
    };
}
