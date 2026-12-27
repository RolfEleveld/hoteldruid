namespace HotelDruid.Channels;

/// <summary>
/// Known OTA horizon rules. The hotel default stays 90 nights. Booking.com
/// and Google publish 370 nights and never less than 365.
/// </summary>
public static class ChannelHorizonStandards
{
    public const int DefaultDays = 370;
    public const int MinimumDays = 365;

    public static bool IsKnown(string? connector)
    {
        var value = (connector ?? "").Trim();
        return value.Equals(ChannelLimits.BookingConnector, StringComparison.OrdinalIgnoreCase)
            || value.Equals("booking", StringComparison.OrdinalIgnoreCase)
            || value.Equals(ChannelLimits.GoogleConnector, StringComparison.OrdinalIgnoreCase)
            || value.Equals("google-hotels", StringComparison.OrdinalIgnoreCase)
            || value.Equals(ChannelLimits.ExpediaConnector, StringComparison.OrdinalIgnoreCase)
            || value.Equals(ChannelLimits.AirbnbConnector, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedConnector(string? connector)
    {
        var value = string.IsNullOrWhiteSpace(connector) ? ChannelLimits.StandInConnector : connector.Trim();
        return value.Equals(ChannelLimits.StandInConnector, StringComparison.OrdinalIgnoreCase)
            || value.Equals(ChannelLimits.CustomConnector, StringComparison.OrdinalIgnoreCase)
            || value.Equals(ChannelLimits.WebsiteConnector, StringComparison.OrdinalIgnoreCase)
            || IsKnown(value);
    }

    public static string NormalizeConnector(string? connector)
    {
        var value = string.IsNullOrWhiteSpace(connector) ? ChannelLimits.StandInConnector : connector.Trim();
        if (value.Equals("booking", StringComparison.OrdinalIgnoreCase))
            return ChannelLimits.BookingConnector;
        if (value.Equals("google-hotels", StringComparison.OrdinalIgnoreCase))
            return ChannelLimits.GoogleConnector;
        return value;
    }

    public static int ForChannel(ChannelRecord channel, int agentHorizonDays)
    {
        var agent = ChannelSnapshotHash.ClampHorizon(agentHorizonDays);
        if (!IsKnown(channel.Connector))
            return channel.AvailabilityHorizonDays > 0
                ? ChannelSnapshotHash.ClampHorizon(channel.AvailabilityHorizonDays)
                : agent;

        var requested = channel.AvailabilityHorizonDays > 0
            ? channel.AvailabilityHorizonDays
            : Math.Max(agent, DefaultDays);
        return ClampKnown(requested);
    }

    public static int ClampKnown(int days)
    {
        if (days <= 0)
            return DefaultDays;
        if (days < MinimumDays)
            return MinimumDays;
        return ChannelSnapshotHash.ClampHorizon(days);
    }

    public static bool SnapshotCoversMinimum(string? from, string? to)
    {
        if (!DateOnly.TryParse(from, out var start) || !DateOnly.TryParse(to, out var end))
            return false;
        return end.DayNumber - start.DayNumber >= MinimumDays;
    }
}
