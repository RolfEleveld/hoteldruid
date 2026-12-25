namespace HotelDruid.Channels;

public sealed class ChannelRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Connector { get; set; } = ChannelLimits.StandInConnector;
    public bool Enabled { get; set; } = true;
    public bool NeedsApproval { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
}

public sealed class ChannelAgentSettings
{
    public string AuthMode { get; set; } = ChannelLimits.AuthServiceAccount;
    public string HotelUrl { get; set; } = ChannelLimits.DefaultHotelUrl;
    public string? PatPath { get; set; }
}

public sealed class ChannelAgentState
{
    public DateTimeOffset? LastTickAt { get; set; }
    public string? LastAuthMode { get; set; }
    public string? LastResult { get; set; }
    public int LastDeliveryCount { get; set; }
    public string? LastError { get; set; }
}

public sealed class ChannelHotelKey
{
    public string Id { get; set; } = ChannelLimits.HotelKeyId;
    public string PublicKeyPem { get; set; } = "";
    public string PrivateKeyPem { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChannelPublicKey
{
    public string PublicKeyPem { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class StandInRequest
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = ChannelLimits.StandInChannelId;
    public string BookingReference { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public string Kind { get; set; } = "reservation";
    public string Status { get; set; } = "queued";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChannelDelivery
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string Kind { get; set; } = "reservation";
    public string Status { get; set; } = "received";
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

public sealed class ChannelStatus
{
    public bool Allowed { get; set; }
    public bool PatAllowed { get; set; }
    public string AuthMode { get; set; } = ChannelLimits.AuthServiceAccount;
    public string HotelUrl { get; set; } = ChannelLimits.DefaultHotelUrl;
    public bool PatFilePresent { get; set; }
    public string? PublicKeyPem { get; set; }
    public DateTimeOffset? KeyCreatedAt { get; set; }
    public ChannelAgentState Agent { get; set; } = new();
    public List<ChannelRecord> Channels { get; set; } = [];
}

public sealed class ChannelAgentWork
{
    public bool Allowed { get; set; }
    public string AuthMode { get; set; } = ChannelLimits.AuthServiceAccount;
    public List<ChannelRecord> Channels { get; set; } = [];
    public List<StandInRequest> Queued { get; set; } = [];
}

public sealed class ChannelTickResult
{
    public bool Ok { get; set; }
    public string Result { get; set; } = "";
    public int Deliveries { get; set; }
    public string? Error { get; set; }
    public ChannelAgentState State { get; set; } = new();
}

public interface IChannelFeatureSwitch
{
    Task<bool> AllowedAsync();
}

public interface IChannelPatSwitch
{
    Task<bool> AllowedAsync();
}
