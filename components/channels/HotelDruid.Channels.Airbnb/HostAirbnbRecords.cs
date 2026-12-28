namespace HotelDruid.Channels.Host;

/// <summary>
/// Per-hotel Airbnb target. Listing and rate-plan maps name the Airbnb codes.
/// A rate-plan map with rows publishes only those hotel offers.
/// </summary>
public sealed class HostAirbnbTarget
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string ListingId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string BaseUrl { get; set; } = HostAirbnb.DefaultBaseUrl;
    public string CurrencyCode { get; set; } = "EUR";
    public int HorizonDays { get; set; } = HostAirbnb.DefaultHorizonDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class HostAirbnbState
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string? LastPushedHash { get; set; }
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public DateTimeOffset? LastAttemptUtc { get; set; }
    public DateTimeOffset? LastFailureUtc { get; set; }
    public string? LastError { get; set; }
    public string? LastPayloadHash { get; set; }
    public bool LastDryRun { get; set; }
    public DateTimeOffset? LastPollUtc { get; set; }
    public DateTimeOffset? LastPollSuccessUtc { get; set; }
    public string? LastPollError { get; set; }
    public int LastPollCount { get; set; }
}

public sealed class HostAirbnbView
{
    public HostAirbnbTarget Target { get; set; } = new();
    public HostAirbnbState State { get; set; } = new();
    public bool CredentialsConfigured { get; set; }
}

public sealed class HostAirbnbPushResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool Skipped { get; set; }
    public bool DryRun { get; set; }
    public bool Accepted { get; set; }
    public string? Hash { get; set; }
    public string? Error { get; set; }
    public HostAirbnbState State { get; set; } = new();
}

public sealed class HostAirbnbCalendarDay
{
    public string Date { get; set; } = "";
    public string ListingId { get; set; } = "";
    public string RatePlanId { get; set; } = "";
    public string OfferId { get; set; } = "";
    public bool Available { get; set; }
    public int Inventory { get; set; }
    public double Price { get; set; }
    public string Currency { get; set; } = "EUR";
}

public sealed class HostAirbnbCalendar
{
    public string ListingId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public List<HostAirbnbCalendarDay> Days { get; set; } = [];
}

public sealed class HostAirbnbPreview
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string Hash { get; set; } = "";
    public HostAirbnbCalendar Calendar { get; set; } = new();
}

public sealed class HostAirbnbPollResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool DryRun { get; set; }
    public int Retrieved { get; set; }
    public int HandedOff { get; set; }
    public int Acknowledged { get; set; }
    public int Skipped { get; set; }
    public string? Error { get; set; }
    public HostAirbnbState State { get; set; } = new();
}

public sealed class HostAirbnbReservationRecord
{
    public string Id { get; set; } = "";
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string Event { get; set; } = HostAirbnbEvents.New;
    public string RequestId { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string Status { get; set; } = "";
    public bool HandedOff { get; set; }
    public bool Acknowledged { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public static class HostAirbnbEvents
{
    public const string New = "new";
    public const string Modified = "modified";
    public const string Cancelled = "cancelled";
}

public sealed class HostAirbnbReservation
{
    public string BookingReference { get; set; } = "";
    public string Event { get; set; } = HostAirbnbEvents.New;
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? GuestName { get; set; }
    public string? FirstName { get; set; }
    public string? GuestEmail { get; set; }
    public string? GuestPhone { get; set; }
    public string? Notes { get; set; }
    public string RequestType { get; set; } = "reservation";
}
