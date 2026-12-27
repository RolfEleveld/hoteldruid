namespace HotelDruid.Channels.Host;

/// <summary>
/// Per-hotel Expedia target. Room and rate-plan maps name the Expedia codes.
/// A rate-plan map with rows publishes only those hotel offers.
/// </summary>
public sealed class HostExpediaTarget
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string PropertyId { get; set; } = "";
    public string BaseUrl { get; set; } = HostExpedia.DefaultBaseUrl;
    public string CurrencyCode { get; set; } = "EUR";
    public int HorizonDays { get; set; } = HostExpedia.DefaultHorizonDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class HostExpediaState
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
}

public sealed class HostExpediaView
{
    public HostExpediaTarget Target { get; set; } = new();
    public HostExpediaState State { get; set; } = new();
}

public sealed class HostExpediaPushResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool Skipped { get; set; }
    public bool DryRun { get; set; }
    public bool Accepted { get; set; }
    public string? Hash { get; set; }
    public string? Error { get; set; }
    public int Messages { get; set; }
    public HostExpediaState State { get; set; } = new();
}

public sealed class HostExpediaMessage
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string Xml { get; set; } = "";
}

public sealed class HostExpediaReservation
{
    public string BookingReference { get; set; } = "";
    public string Event { get; set; } = "created";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? GuestName { get; set; }
    public string? GuestEmail { get; set; }
    public string? GuestPhone { get; set; }
    public string? Notes { get; set; }
    public string RequestType { get; set; } = "reservation";
}
