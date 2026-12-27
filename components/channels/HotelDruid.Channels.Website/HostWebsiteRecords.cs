namespace HotelDruid.Channels.Host;

/// <summary>
/// Per-hotel website sales channel. The hotel website quotes and books through
/// the hosted widget. Enabled offer ids, when present, keep only those offers.
/// </summary>
public sealed class HostWebsiteTarget
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "website";
    public string LandingPageBaseUrl { get; set; } = "";
    public List<string> EnabledOfferIds { get; set; } = [];
    public List<string> EnabledTariffIds { get; set; } = [];
    public bool Enabled { get; set; }
}

public sealed class HostWebsiteState
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "website";
    public DateTimeOffset? LastQuoteUtc { get; set; }
    public DateTimeOffset? LastRequestUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class HostWebsiteView
{
    public HostWebsiteTarget Target { get; set; } = new();
    public HostWebsiteState State { get; set; } = new();
}
