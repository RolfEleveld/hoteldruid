namespace HotelDruid.Channels;

/// <summary>
/// Local stand-in for an OTA connector. It queues reservation-style requests
/// in the hotel data folder and hands them to the agent tick. Real connectors
/// belong to a later slice.
/// </summary>
public sealed class StandInConnector
{
    private readonly ChannelFileStore _store;

    public StandInConnector(ChannelFileStore store)
    {
        _store = store;
    }

    public async Task<StandInRequest> QueueAsync(StandInRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Id))
            request.Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(request.ChannelId))
            request.ChannelId = ChannelLimits.StandInChannelId;
        if (string.IsNullOrWhiteSpace(request.BookingReference))
            request.BookingReference = "stand-in-" + request.Id[..8];
        request.Kind = ChannelReservationRules.NormalizeKind(request.Kind);
        request.Guests = request.Guests < 1 ? 1 : request.Guests;
        request.Status = ChannelLimits.StatusQueued;
        request.CreatedAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(ChannelLimits.StandInCollection, request.Id, request);
        return request;
    }

    public async Task<IReadOnlyList<StandInRequest>> PullQueuedAsync(string channelId)
    {
        var rows = await _store.ListAsync<StandInRequest>(ChannelLimits.StandInCollection);
        return rows
            .Where(row => string.Equals(row.ChannelId, channelId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.Status, ChannelLimits.StatusQueued, StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.CreatedAt)
            .ToList();
    }

    public async Task MarkDeliveredAsync(StandInRequest request)
    {
        request.Status = ChannelLimits.StatusDelivered;
        await _store.SaveAsync(ChannelLimits.StandInCollection, request.Id, request);
    }
}
