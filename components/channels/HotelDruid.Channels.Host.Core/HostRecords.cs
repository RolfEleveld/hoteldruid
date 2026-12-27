using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public sealed class HostTokenRecord
{
    public string Id { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Role { get; set; } = "";
    public string Name { get; set; } = "";
    public string HotelId { get; set; } = "hotel";
    public string? ChannelId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public bool Revoked { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? ReplacedBy { get; set; }
}

public sealed class HostTokenPublic
{
    public string Id { get; set; } = "";
    public string Role { get; set; } = "";
    public string Name { get; set; } = "";
    public string HotelId { get; set; } = "hotel";
    public string? ChannelId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public bool Revoked { get; set; }
}

public sealed class HostTokenCreated
{
    public string Token { get; set; } = "";
    public HostTokenPublic Record { get; set; } = new();
}

public sealed class HostTokenWrite
{
    public string? Role { get; set; }
    public string? Name { get; set; }
    public string? HotelId { get; set; }
    public string? ChannelId { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class HostHotelRecord
{
    public string Id { get; set; } = "hotel";
    public string PublicKeyPem { get; set; } = "";
    public DateTimeOffset? PublicKeyAt { get; set; }
}

public sealed class HostCachedAvailability
{
    public string ChannelId { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Hash { get; set; } = "";
    public int Version { get; set; }
    public DateTimeOffset PublishedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public ChannelAvailabilitySnapshot Snapshot { get; set; } = new();
}

public sealed class HostCachedRates
{
    public string ChannelId { get; set; } = "";
    public string Hash { get; set; } = "";
    public int Version { get; set; }
    public DateTimeOffset PublishedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public List<ChannelOffer> Offers { get; set; } = [];
    public List<ChannelRoomRatePlans> RatePlans { get; set; } = [];
    public string Currency { get; set; } = "EUR";
    public bool NeedsApproval { get; set; } = true;
    public List<ChannelRoomType> RoomTypes { get; set; } = [];
    public List<ChannelOfferRate> OfferRates { get; set; } = [];
}

/// <summary>
/// Delivery state kept on the hosted agent. Customer fields are never stored.
/// </summary>
public sealed class HostDeliveryRecord
{
    public string RequestId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string ArrivalDate { get; set; } = "";
    public string DepartureDate { get; set; } = "";
    public string RequestType { get; set; } = ChannelLimits.KindReservation;
    public string Status { get; set; } = ChannelHostStatus.Forwarded;
    public string? ConfirmationCode { get; set; }
    public string? BookingId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
}

public sealed class HostPendingRecord
{
    public string RequestId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string ArrivalDate { get; set; } = "";
    public string DepartureDate { get; set; } = "";
    public string Status { get; set; } = ChannelHostStatus.PendingAtAgent;
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public ChannelHostEncryptedBlob Encrypted { get; set; } = new();
}

public sealed class HostPublicKeyWrite
{
    public string? PublicKeyPem { get; set; }
}

public sealed class HostIncomingHandoff
{
    public bool ActionTaken { get; set; }
    public int Status { get; set; }
    public string? Error { get; set; }
    public HostDeliveryRecord? Delivery { get; set; }
}

public static class HostCollections
{
    public const string Tokens = "host_tokens";
    public const string Hotels = "host_hotels";
    public const string Availability = "host_availability";
    public const string Rates = "host_rates";
    public const string Deliveries = "host_deliveries";
    public const string Pending = "host_pending";
    public const string GoogleAri = "host_google_ari";
    public const string GoogleAriState = "host_google_ari_state";
    public const string Booking = "host_booking";
    public const string BookingState = "host_booking_state";
    public const string BookingReservations = "host_booking_reservations";
    public const string Expedia = "host_expedia";
    public const string ExpediaState = "host_expedia_state";
    public const string ExpediaReservations = "host_expedia_reservations";
    public const string Airbnb = "host_airbnb";
    public const string AirbnbState = "host_airbnb_state";
    public const string AirbnbReservations = "host_airbnb_reservations";
    public const string Website = "host_website";
    public const string WebsiteState = "host_website_state";
}
