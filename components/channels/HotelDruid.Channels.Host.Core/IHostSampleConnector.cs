namespace HotelDruid.Channels.Host;

public interface IHostSampleConnector
{
    Task<HostSampleOtaView?> ReadAsync(string hotelId);
    Task<(HostSampleOtaView? View, string? Error)> SaveAsync(string hotelId, HostSampleOtaTarget incoming);
    Task<bool> DeleteAsync(string hotelId);
}
