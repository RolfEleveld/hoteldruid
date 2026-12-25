namespace HotelDruid.Channels;

/// <summary>
/// Saves an incoming channel reservation through the hotel booking path.
/// The channel add-on assigns the room; the hotel stores the stay.
/// </summary>
public interface IChannelBookingSink
{
    Task<ChannelBookingAcceptResult?> FindExistingAsync(string channelId, string bookingReference);
    Task<ChannelBookingAcceptResult> AcceptAsync(ChannelBookingAcceptRequest request);
}

/// <summary>
/// Used when the hotel booking path is not wired, for example in channel unit tests
/// that only check delivery files.
/// </summary>
public sealed class NullChannelBookingSink : IChannelBookingSink
{
    public static NullChannelBookingSink Instance { get; } = new();

    public Task<ChannelBookingAcceptResult?> FindExistingAsync(string channelId, string bookingReference)
        => Task.FromResult<ChannelBookingAcceptResult?>(null);

    public Task<ChannelBookingAcceptResult> AcceptAsync(ChannelBookingAcceptRequest request)
        => Task.FromResult(new ChannelBookingAcceptResult
        {
            RoomId = request.RoomId,
            Status = ChannelLimits.StatusReceived,
            Note = request.Note
        });
}
