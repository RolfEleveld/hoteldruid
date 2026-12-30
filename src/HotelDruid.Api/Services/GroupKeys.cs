using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>A group is rooms that share a group code, or one channel reservation with several rooms.</summary>
public static class GroupKeys
{
    public static string? For(BookingStorageModel booking)
    {
        if (!string.IsNullOrWhiteSpace(booking.GroupCode))
            return "g:" + booking.GroupCode.Trim();
        if (!string.IsNullOrWhiteSpace(booking.Source)
            && !string.IsNullOrWhiteSpace(booking.ExternalReference)
            && !IsDeskSource(booking.Source))
            return "o:" + booking.Source.Trim() + ":" + booking.ExternalReference.Trim();
        return null;
    }

    public static bool IsDeskSource(string? source)
        => source is "desk" or "phone" or "email" or "homepage";
    }

    public static bool Matches(BookingStorageModel booking, string groupKey)
        => string.Equals(For(booking), groupKey, StringComparison.OrdinalIgnoreCase);

    public static string FromRequest(string? groupKey, string? groupCode, string? channel, string? externalReference)
    {
        if (!string.IsNullOrWhiteSpace(groupKey))
            return groupKey.Trim();
        if (!string.IsNullOrWhiteSpace(groupCode))
            return "g:" + groupCode.Trim();
        if (!string.IsNullOrWhiteSpace(channel) && !string.IsNullOrWhiteSpace(externalReference))
            return "o:" + channel.Trim() + ":" + externalReference.Trim();
        throw new BillingException("A group code or a channel reservation is required.");
    }
}
