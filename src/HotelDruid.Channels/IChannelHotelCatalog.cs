namespace HotelDruid.Channels;

/// <summary>
/// Rooms and tariffs already stored by the hotel. The channel add-on reads them
/// and does not keep a second copy of room or tariff files.
/// </summary>
public interface IChannelHotelCatalog
{
    Task<IReadOnlyList<ChannelRoomInfo>> ListRoomsAsync();
    Task<ChannelRoomInfo?> GetRoomAsync(string id);
    Task<ChannelTariffInfo?> GetTariffAsync(string id);
    Task<IReadOnlyList<ChannelTariffInfo>> ListTariffsAsync();
    Task<bool> TariffAssignedToRoomAsync(string tariffId, string roomId);
    Task<IReadOnlyList<ChannelStayInfo>> ListOccupyingStaysAsync();
    Task<string> CurrencyAsync() => Task.FromResult("EUR");
    Task<IReadOnlyList<ChannelTariffSeason>> ListTariffSeasonsAsync()
        => Task.FromResult<IReadOnlyList<ChannelTariffSeason>>([]);
}

public sealed class EmptyChannelHotelCatalog : IChannelHotelCatalog
{
    public Task<IReadOnlyList<ChannelRoomInfo>> ListRoomsAsync()
        => Task.FromResult<IReadOnlyList<ChannelRoomInfo>>([]);

    public Task<ChannelRoomInfo?> GetRoomAsync(string id)
        => Task.FromResult<ChannelRoomInfo?>(null);

    public Task<ChannelTariffInfo?> GetTariffAsync(string id)
        => Task.FromResult<ChannelTariffInfo?>(null);

    public Task<IReadOnlyList<ChannelTariffInfo>> ListTariffsAsync()
        => Task.FromResult<IReadOnlyList<ChannelTariffInfo>>([]);

    public Task<bool> TariffAssignedToRoomAsync(string tariffId, string roomId)
        => Task.FromResult(false);

    public Task<IReadOnlyList<ChannelStayInfo>> ListOccupyingStaysAsync()
        => Task.FromResult<IReadOnlyList<ChannelStayInfo>>([]);

    public Task<string> CurrencyAsync()
        => Task.FromResult("EUR");

    public Task<IReadOnlyList<ChannelTariffSeason>> ListTariffSeasonsAsync()
        => Task.FromResult<IReadOnlyList<ChannelTariffSeason>>([]);
}
