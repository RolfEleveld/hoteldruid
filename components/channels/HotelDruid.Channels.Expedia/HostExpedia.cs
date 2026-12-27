using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Sample Expedia connector. It uses the hosted file store and the same
/// admin-token routes as Booking.com and Google. Live Expedia traffic is not
/// implemented. A custom connector can copy this shape.
/// </summary>
public sealed class HostExpedia : IHostSampleConnector
{
    public const string ConnectorId = ChannelLimits.ExpediaConnector;
    public const string Collection = "host_expedia";

    private readonly HostFileStore _store;
    private readonly HostOptions _options;

    public HostExpedia(HostFileStore store, HostOptions options)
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
