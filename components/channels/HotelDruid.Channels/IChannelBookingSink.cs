namespace HotelDruid.Channels;

/// <summary>
/// Saves an incoming channel reservation through the hotel booking path.
/// The channel add-on assigns the room; the hotel stores the stay.
/// </summary>
public interface IChannelBookingSink
{
    Task<ChannelBookingAcceptResult?> FindExistingAsync(string channelId, string bookingReference);
    Task<IReadOnlyList<ChannelBookingAcceptResult>> ListExistingAsync(string channelId, string bookingReference);
    Task EnsureGroupAsync(string groupCode, string groupName);
    Task<ChannelBookingAcceptResult> AcceptAsync(ChannelBookingAcceptRequest request);
    Task<ChannelBookingAcceptResult> UpdateAsync(ChannelBookingAcceptRequest request);
    Task<ChannelBookingAcceptResult> CancelAsync(string channelId, string bookingReference, string? note);
    Task<ChannelBookingAcceptResult> CancelStayAsync(string bookingId, string? note);
    Task<ChannelBookingAcceptResult> ConfirmGroupAsync(string groupCode);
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

    public Task<IReadOnlyList<ChannelBookingAcceptResult>> ListExistingAsync(string channelId, string bookingReference)
        => Task.FromResult<IReadOnlyList<ChannelBookingAcceptResult>>([]);

    public Task EnsureGroupAsync(string groupCode, string groupName)
        => Task.CompletedTask;

    public Task<ChannelBookingAcceptResult> AcceptAsync(ChannelBookingAcceptRequest request)
        => Task.FromResult(new ChannelBookingAcceptResult
        {
            RoomId = request.RoomId,
            Status = ChannelLimits.StatusReceived,
            Note = request.Note
        });

    public Task<ChannelBookingAcceptResult> UpdateAsync(ChannelBookingAcceptRequest request)
        => AcceptAsync(request);

    public Task<ChannelBookingAcceptResult> CancelAsync(string channelId, string bookingReference, string? note)
        => Task.FromResult(new ChannelBookingAcceptResult
        {
            Status = ChannelLimits.StatusCancelled,
            Note = note
        });

    public Task<ChannelBookingAcceptResult> CancelStayAsync(string bookingId, string? note)
        => CancelAsync("", bookingId, note);

    public Task<ChannelBookingAcceptResult> ConfirmGroupAsync(string groupCode)
        => Task.FromResult(new ChannelBookingAcceptResult
        {
            GroupCode = groupCode,
            Status = ChannelLimits.StatusConfirmed
        });
}
