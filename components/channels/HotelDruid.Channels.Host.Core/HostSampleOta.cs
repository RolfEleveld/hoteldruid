namespace HotelDruid.Channels.Host;

public sealed class HostSampleOtaTarget
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string PropertyId { get; set; } = "";
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class HostSampleOtaState
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string Connector { get; set; } = "";
    public string LastResult { get; set; } = "sample";
    public DateTimeOffset? LastAttemptUtc { get; set; }
}

public sealed class HostSampleOtaView
{
    public HostSampleOtaTarget Target { get; set; } = new();
    public HostSampleOtaState State { get; set; } = new();
}

/// <summary>
/// Shared sample-connector store. Expedia, Airbnb, and a custom API use this
/// same file shape, the same hotel id rule, and the same secure-path gate.
/// </summary>
public static class HostSampleOta
{
    public static async Task<HostSampleOtaView?> ReadAsync(HostFileStore store, string collection, string hotelId, string connector)
    {
        var id = HostHotelId.Normalize(hotelId);
        var target = await store.GetAsync<HostSampleOtaTarget>(collection, id);
        if (target is null)
            return null;
        var state = await store.GetAsync<HostSampleOtaState>(collection + "_state", id)
            ?? new HostSampleOtaState { HotelId = id, ChannelId = target.ChannelId, Connector = connector };
        return new HostSampleOtaView { Target = target, State = state };
    }

    public static async Task<(HostSampleOtaView? View, string? Error)> SaveAsync(
        HostFileStore store,
        HostOptions options,
        string collection,
        string hotelId,
        HostSampleOtaTarget incoming,
        string connector)
    {
        var id = HostHotelId.Normalize(hotelId);
        if (string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PropertyId))
            return (null, "property-required");
        if (incoming.Enabled && !options.SecurePath)
            return (null, "secure-path-required");

        var target = new HostSampleOtaTarget
        {
            HotelId = id,
            ChannelId = incoming.ChannelId.Trim(),
            PropertyId = (incoming.PropertyId ?? "").Trim(),
            Enabled = incoming.Enabled,
            DryRun = true
        };
        await store.SaveAsync(collection, id, target);
        var state = new HostSampleOtaState
        {
            HotelId = id,
            ChannelId = target.ChannelId,
            Connector = connector,
            LastResult = "sample-dry-run",
            LastAttemptUtc = DateTimeOffset.UtcNow
        };
        await store.SaveAsync(collection + "_state", id, state);
        return (new HostSampleOtaView { Target = target, State = state }, null);
    }

    public static async Task<bool> DeleteAsync(HostFileStore store, string collection, string hotelId)
    {
        var id = HostHotelId.Normalize(hotelId);
        var existing = await store.GetAsync<HostSampleOtaTarget>(collection, id);
        if (existing is null)
            return false;
        await store.DeleteAsync(collection, id);
        await store.DeleteAsync(collection + "_state", id);
        return true;
    }
}
