using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Sample custom API connector. A hotel copies this shape, keeps the same
/// admin-token routes, and replaces the dry-run body with its own API.
/// </summary>
public sealed class HostCustomApi : IHostSampleConnector
{
    public const string ConnectorId = ChannelLimits.CustomConnector;
    public const string Collection = "host_custom";

    private readonly HostFileStore _store;
    private readonly HostOptions _options;

    public HostCustomApi(HostFileStore store, HostOptions options)
    {
        _store = store;
        _options = options;
    }

    public Task<HostSampleOtaView?> ReadAsync(string hotelId)
        => HostSampleOta.ReadAsync(_store, Collection, hotelId, ConnectorId);

    public Task<(HostSampleOtaView? View, string? Error)> SaveAsync(string hotelId, HostSampleOtaTarget incoming)
        => HostSampleOta.SaveAsync(_store, _options, Collection, hotelId, incoming, ConnectorId);

    public Task<bool> DeleteAsync(string hotelId)
        => HostSampleOta.DeleteAsync(_store, Collection, hotelId);
}
