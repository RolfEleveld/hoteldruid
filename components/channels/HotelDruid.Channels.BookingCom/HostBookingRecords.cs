namespace HotelDruid.Channels.Host;

/// <summary>
/// Per-hotel Booking.com Connectivity target. Stored as one JSON file.
/// Machine-account secrets stay in environment or host config, never here.
/// </summary>
public sealed class HostBookingTarget
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string BookingHotelId { get; set; } = "";
    public string Username { get; set; } = "";
    public string BaseUrl { get; set; } = HostBookingCom.DefaultBaseUrl;
    public string SecureBaseUrl { get; set; } = HostBookingCom.DefaultSecureBaseUrl;
    public string CurrencyCode { get; set; } = "EUR";
    public int HorizonDays { get; set; } = HostBookingCom.DefaultHorizonDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; }
    public bool ExchangePaymentDetails { get; set; }
    public bool ExchangePaymentDetailsLocked { get; set; } = true;
}

public sealed class HostBookingReportResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool DryRun { get; set; }
    public bool Accepted { get; set; }
    public string? Error { get; set; }
    public string? Xml { get; set; }
}

/// <summary>
/// Delivery state for one Booking.com target. lastPushedHash advances only
/// after Booking.com accepts the payload.
/// </summary>
public sealed class HostBookingState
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
    public DateTimeOffset? LastReportUtc { get; set; }
    public DateTimeOffset? LastReportSuccessUtc { get; set; }
    public string? LastReportError { get; set; }
    public string? LastReportStatus { get; set; }
    public bool LastReportDryRun { get; set; }
}

public sealed class HostBookingView
{
    public HostBookingTarget Target { get; set; } = new();
    public HostBookingState State { get; set; } = new();
    public bool CredentialsConfigured { get; set; }
}

public sealed class HostBookingPushResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool Skipped { get; set; }
    public bool DryRun { get; set; }
    public bool Accepted { get; set; }
    public string? Hash { get; set; }
    public string? Error { get; set; }
    public int Messages { get; set; }
    public HostBookingState State { get; set; } = new();
}

public sealed class HostBookingPreview
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string Hash { get; set; } = "";
    public List<HostBookingMessage> Messages { get; set; } = [];
}

public sealed class HostBookingMessage
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string Xml { get; set; } = "";
}

public sealed class HostBookingPollResult
{
    public string HotelId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool DryRun { get; set; }
    public int Retrieved { get; set; }
    public int HandedOff { get; set; }
    public int Acknowledged { get; set; }
    public int Skipped { get; set; }
    public string? Error { get; set; }
    public HostBookingState State { get; set; } = new();
}

/// <summary>
/// One Booking.com reservation event kept without guest details.
/// Acknowledgment is stored only after the hotel or the encrypted queue acted.
/// </summary>
public sealed class HostBookingReservationRecord
{
    public string Id { get; set; } = "";
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string Event { get; set; } = HostBookingEvents.New;
    public string RequestId { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string Status { get; set; } = "";
    public bool HandedOff { get; set; }
    public bool Acknowledged { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public static class HostBookingEvents
{
    public const string New = "new";
    public const string Modified = "modified";
    public const string Cancelled = "cancelled";
}

public sealed class HostBookingReservation
{
    public string BookingReference { get; set; } = "";
    public string Event { get; set; } = HostBookingEvents.New;
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Notes { get; set; }
    public int Guests { get; set; } = 1;
    public string? RoomTypeId { get; set; }
    public string? OfferId { get; set; }
    public string? BookingRoomTypeId { get; set; }
    public string? BookingRatePlanId { get; set; }
    public double? Amount { get; set; }
    public string? Currency { get; set; }
    /// <summary>True when the reservation XML carried a guarantee. Card numbers are never copied.</summary>
    public bool HasPaymentGuarantee { get; set; }
    public string Status { get; set; } = "";
    public string? GroupCode { get; set; }
    public string? GroupName { get; set; }
    public List<HostBookingRoomStay> Rooms { get; set; } = [];
}

public sealed class HostBookingRoomStay
{
    public int Index { get; set; } = 1;
    public string? BookingReference { get; set; }
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public int Guests { get; set; } = 1;
    public string? RoomTypeId { get; set; }
    public string? OfferId { get; set; }
    public string? BookingRoomTypeId { get; set; }
    public string? BookingRatePlanId { get; set; }
}

public sealed class HostIncomingHandoff
{
    public bool ActionTaken { get; set; }
    public int Status { get; set; }
    public string? Error { get; set; }
    public HostDeliveryRecord? Delivery { get; set; }
}
