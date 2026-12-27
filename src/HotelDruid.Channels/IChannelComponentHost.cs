namespace HotelDruid.Channels;

/// <summary>
/// Hotel-side actions when a channel component is added.
/// A plain hotel never calls this.
/// </summary>
public interface IChannelComponentHost
{
    Task EnableChannelsAsync();
}
