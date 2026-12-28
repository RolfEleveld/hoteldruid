namespace HotelDruid.Channels.Host;

/// <summary>
/// Per-hotel Google Hotels ARI target. Stored as one JSON file. No database.
/// </summary>
public sealed class HostGoogleAriTarget
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string PartnerId { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string GoogleHotelId { get; set; } = "";
    public string BaseUrl { get; set; } = HostGoogleAri.DefaultBaseUrl;
    public string LandingPageBaseUrl { get; set; } = "";
    public string PropertyName { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public string CurrencyCode { get; set; } = "EUR";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string Phone { get; set; } = "";
    public int HorizonDays { get; set; } = HostGoogleAri.DefaultHorizonDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; }
}

/// <summary>
/// Delivery state for one Google ARI target. lastPushedHash advances only
/// after Google accepts the payload.
/// </summary>
public sealed class HostGoogleAriState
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

public sealed class HostGoogleAriView
{
    public HostGoogleAriTarget Target { get; set; } = new();
    public HostGoogleAriState State { get; set; } = new();
}

public sealed class HostGoogleAriPushResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool Skipped { get; set; }
    public bool DryRun { get; set; }
    public bool Accepted { get; set; }
    public string? Hash { get; set; }
    public string? Error { get; set; }
    public int Messages { get; set; }
    public HostGoogleAriState State { get; set; } = new();
}

public sealed class HostGoogleAriMessage
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string Xml { get; set; } = "";
}

public sealed class HostGoogleAriPreview
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string Hash { get; set; } = "";
    public string HotelListXml { get; set; } = "";
    public string LandingPagesXml { get; set; } = "";
    public List<HostGoogleAriMessage> Messages { get; set; } = [];
}
