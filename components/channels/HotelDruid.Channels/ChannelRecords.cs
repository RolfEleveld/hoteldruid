namespace HotelDruid.Channels;

public sealed class ChannelRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Connector { get; set; } = ChannelLimits.StandInConnector;
    public bool Enabled { get; set; } = true;
    public bool NeedsApproval { get; set; } = true;
    public int AvailabilityHorizonDays { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
}

/// <summary>
/// Booking.com hotel, room-type, and offer mapping kept on the hotel.
/// The hosted agent receives this over the outbound socket. Machine-account
/// passwords stay on the hosted agent.
/// </summary>
public sealed class ChannelBookingMapping
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string BookingHotelId { get; set; } = "";
    public string Username { get; set; } = "";
    public string CurrencyCode { get; set; } = "EUR";
    public int HorizonDays { get; set; } = ChannelHorizonStandards.DefaultDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
    /// <summary>Always false while <see cref="ChannelLimits.ExchangeOtaPaymentDetails"/> is off.</summary>
    public bool ExchangePaymentDetails { get; set; }
    /// <summary>The desk cannot change payment-detail exchange.</summary>
    public bool ExchangePaymentDetailsLocked { get; set; } = true;
}

/// <summary>
/// A desk action the hosted agent still has to report to Booking.com.
/// Card numbers are never stored on this record.
/// </summary>
public sealed class ChannelBookingReport
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string? RoomReservationId { get; set; }
    public string Kind { get; set; } = ChannelLimits.ReportNoShow;
    public bool WaivedFees { get; set; }
    public string Status { get; set; } = ChannelLimits.ReportPending;
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>
/// Latest Booking.com delivery state copied from the hosted agent.
/// The hotel stores no machine-account password here.
/// </summary>
public sealed class ChannelBookingDeliveryState
{
    public string ChannelId { get; set; } = "";
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public DateTimeOffset? LastAttemptUtc { get; set; }
    public DateTimeOffset? LastFailureUtc { get; set; }
    public string? LastError { get; set; }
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

/// <summary>
/// Desk view of Booking.com mapping, hosted delivery state, and queued reports.
/// </summary>
public sealed class ChannelBookingStatus
{
    public ChannelBookingMapping Mapping { get; set; } = new();
    public ChannelBookingDeliveryState Delivery { get; set; } = new();
    public List<ChannelBookingReport> Reports { get; set; } = [];
}

/// <summary>
/// Google Hotels mapping kept on the hotel. The hosted agent receives this
/// over the outbound socket. Google authenticates ARI uploads by IP allowlisting.
/// </summary>
public sealed class ChannelGoogleMapping
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string PartnerId { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string GoogleHotelId { get; set; } = "";
    public string LandingPageBaseUrl { get; set; } = "";
    public string PropertyName { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public string CurrencyCode { get; set; } = "EUR";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string Phone { get; set; } = "";
    public int HorizonDays { get; set; } = ChannelHorizonStandards.DefaultDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class ChannelGoogleDeliveryState
{
    public string ChannelId { get; set; } = "";
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public DateTimeOffset? LastAttemptUtc { get; set; }
    public DateTimeOffset? LastFailureUtc { get; set; }
    public string? LastError { get; set; }
    public bool LastDryRun { get; set; }
}

public sealed class ChannelGoogleStatus
{
    public ChannelGoogleMapping Mapping { get; set; } = new();
    public ChannelGoogleDeliveryState Delivery { get; set; } = new();
}

/// <summary>
/// Expedia property, room-type, and offer mapping kept on the hotel.
/// The hosted agent receives this over the outbound socket. The partner
/// password stays on the hosted agent.
/// </summary>
public sealed class ChannelExpediaMapping
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string PropertyId { get; set; } = "";
    public string Username { get; set; } = "";
    public string CurrencyCode { get; set; } = "EUR";
    public int HorizonDays { get; set; } = ChannelHorizonStandards.DefaultDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class ChannelExpediaDeliveryState
{
    public string ChannelId { get; set; } = "";
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public DateTimeOffset? LastAttemptUtc { get; set; }
    public DateTimeOffset? LastFailureUtc { get; set; }
    public string? LastError { get; set; }
    public bool LastDryRun { get; set; }
    public DateTimeOffset? LastPollUtc { get; set; }
    public DateTimeOffset? LastPollSuccessUtc { get; set; }
    public string? LastPollError { get; set; }
    public int LastPollCount { get; set; }
}

public sealed class ChannelExpediaStatus
{
    public ChannelExpediaMapping Mapping { get; set; } = new();
    public ChannelExpediaDeliveryState Delivery { get; set; } = new();
}

/// <summary>
/// Airbnb listing, room-type, and offer mapping kept on the hotel.
/// The hosted agent receives this over the outbound socket. The access
/// token stays on the hosted agent.
/// </summary>
public sealed class ChannelAirbnbMapping
{
    public string HotelId { get; set; } = "hotel";
    public string ChannelId { get; set; } = "";
    public string ListingId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string CurrencyCode { get; set; } = "EUR";
    public int HorizonDays { get; set; } = ChannelHorizonStandards.DefaultDays;
    public Dictionary<string, string> RoomTypeMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RatePlanMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class ChannelAirbnbDeliveryState
{
    public string ChannelId { get; set; } = "";
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public DateTimeOffset? LastAttemptUtc { get; set; }
    public DateTimeOffset? LastFailureUtc { get; set; }
    public string? LastError { get; set; }
    public bool LastDryRun { get; set; }
    public DateTimeOffset? LastPollUtc { get; set; }
    public DateTimeOffset? LastPollSuccessUtc { get; set; }
    public string? LastPollError { get; set; }
    public int LastPollCount { get; set; }
}

public sealed class ChannelAirbnbStatus
{
    public ChannelAirbnbMapping Mapping { get; set; } = new();
    public ChannelAirbnbDeliveryState Delivery { get; set; } = new();
}

public sealed class ChannelAgentSettings
{
    public string AuthMode { get; set; } = ChannelLimits.AuthServiceAccount;
    public string HotelUrl { get; set; } = ChannelLimits.DefaultHotelUrl;
    public string? PatPath { get; set; }
    public string? HostedUrl { get; set; }
    public string? HostedTokenPath { get; set; }
    public int AvailabilityHorizonDays { get; set; }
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
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? RoomId { get; set; }
    public string Kind { get; set; } = ChannelLimits.KindReservation;
    public string Status { get; set; } = ChannelLimits.StatusQueued;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChannelDelivery
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string Kind { get; set; } = ChannelLimits.KindReservation;
    public string Event { get; set; } = ChannelLimits.EventNew;
    public string Status { get; set; } = ChannelLimits.StatusReceived;
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? RoomId { get; set; }
    public string? BookingId { get; set; }
    public string? ConfirmationCode { get; set; }
    public bool Duplicate { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>
/// An incoming OTA reservation. The hotel saves it through the shared booking path.
/// </summary>
public sealed class ChannelIncomingReservation
{
    public string? Id { get; set; }
    public string ChannelId { get; set; } = ChannelLimits.StandInChannelId;
    public string BookingReference { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Note { get; set; }
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? RoomId { get; set; }
    public string Kind { get; set; } = ChannelLimits.KindReservation;
    public string Event { get; set; } = ChannelLimits.EventNew;
    public string? GroupCode { get; set; }
    public string? GroupName { get; set; }
    public List<ChannelIncomingRoomStay> Rooms { get; set; } = [];
}

public sealed class ChannelIncomingRoomStay
{
    public int Index { get; set; } = 1;
    public string? BookingReference { get; set; }
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? RoomId { get; set; }
}

/// <summary>
/// What the shared booking path stored for one incoming reservation.
/// </summary>
public sealed class ChannelBookingAcceptRequest
{
    public string ChannelId { get; set; } = "";
    public string ChannelName { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public DateOnly Arrival { get; set; }
    public DateOnly Departure { get; set; }
    public string LastName { get; set; } = "Guest";
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public int Guests { get; set; } = 1;
    public string? RoomId { get; set; }
    public string? TariffId { get; set; }
    public bool Confirm { get; set; }
    public string? Note { get; set; }
    public string Event { get; set; } = ChannelLimits.EventNew;
    public string? BookingId { get; set; }
    public string? GroupCode { get; set; }
    public string? GroupName { get; set; }
    public int? RoomIndex { get; set; }
    public string? RoomReference { get; set; }
    public string? ClientId { get; set; }
    public HotelDruid.Shared.CancellationPolicyDto? CancellationPolicy { get; set; }
}

public sealed class ChannelBookingAcceptResult
{
    public string? BookingId { get; set; }
    public string? ConfirmationCode { get; set; }
    public string? RoomId { get; set; }
    public string Status { get; set; } = ChannelLimits.StatusWaiting;
    public bool Duplicate { get; set; }
    public string? Note { get; set; }
    public string? GroupCode { get; set; }
    public string? ClientId { get; set; }
    public int? RoomIndex { get; set; }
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
    public List<ChannelRoomType> RoomTypes { get; set; } = [];
    public List<ChannelOffer> Offers { get; set; } = [];
    public List<ChannelSet> Sets { get; set; } = [];
    public List<ChannelAvailabilitySnapshot> Availability { get; set; } = [];
}

/// <summary>
/// A named group of hotel rooms that a channel can sell as one product.
/// Membership lives here so room files stay unchanged.
/// </summary>
public sealed class ChannelRoomType
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int? MaxGuests { get; set; }
    public List<string> RoomIds { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A sellable offer: one room type and one Daily tariff that is assigned
/// to every room of that type. Weekly and Monthly tariffs stay on the desk.
/// </summary>
public sealed class ChannelOffer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string RoomTypeId { get; set; } = "";
    public string TariffId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A channel set: the Daily offers one channel sells, with an optional
/// allotment and a stop-sell. Weekly and Monthly tariffs stay off the set.
/// </summary>
public sealed class ChannelSet
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public List<string> OfferIds { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public bool Closed { get; set; }
    public int? Allotment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChannelRoomInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Capacity { get; set; }
    public string? Condition { get; set; }
}

/// <summary>
/// A stay that holds a room. Departure morning is free for the next arrival.
/// </summary>
public sealed class ChannelStayInfo
{
    public string? BookingId { get; set; }
    public string RoomId { get; set; } = "";
    public DateOnly Arrival { get; set; }
    public DateOnly Departure { get; set; }
}

public sealed class ChannelNightAvailability
{
    public string Date { get; set; } = "";
    public int FreeRooms { get; set; }
    public int Published { get; set; }
}

public sealed class ChannelOfferAvailability
{
    public string OfferId { get; set; } = "";
    public string OfferName { get; set; } = "";
    public string RoomTypeId { get; set; } = "";
    public string TariffId { get; set; } = "";
    public string RateUnit { get; set; } = ChannelOfferRules.Daily;
    public List<ChannelNightAvailability> Nights { get; set; } = [];
}

public sealed class ChannelSetAvailability
{
    public string SetId { get; set; } = "";
    public string SetName { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public bool Closed { get; set; }
    public int? Allotment { get; set; }
    public List<ChannelOfferAvailability> Offers { get; set; } = [];
}

public sealed class ChannelAvailabilityResult
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? ChannelId { get; set; }
    public List<ChannelSetAvailability> Sets { get; set; } = [];
}

public sealed class ChannelAvailabilitySnapshot
{
    public string ChannelId { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public DateTimeOffset ComputedAt { get; set; }
    public string Hash { get; set; } = "";
    public int Version { get; set; }
    public List<ChannelSetAvailability> Sets { get; set; } = [];
}

public sealed class ChannelTariffInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string RateUnit { get; set; } = ChannelOfferRules.Daily;
    public bool IsActive { get; set; } = true;
    public double PricePerNight { get; set; }
    public double? PricePerPerson { get; set; }
}

/// <summary>
/// A seasonal adjustment on a Daily tariff. The hosted quote uses the same
/// FixedOverride, AmountAdjustment, and PercentageAdjustment rules as the desk.
/// </summary>
public sealed class ChannelTariffSeason
{
    public string TariffId { get; set; } = "";
    public string? Name { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string AdjustmentType { get; set; } = "PercentageAdjustment";
    public double Value { get; set; }
}

public sealed class ChannelNightRate
{
    public string Date { get; set; } = "";
    public double Price { get; set; }
}

/// <summary>
/// Daily prices for one offer across the availability horizon. Price is the
/// room charge for that night after any season that covers the night.
/// PricePerPerson stays per extra guest per night.
/// </summary>
public sealed class ChannelOfferRate
{
    public string OfferId { get; set; } = "";
    public string OfferName { get; set; } = "";
    public string RoomTypeId { get; set; } = "";
    public string TariffId { get; set; } = "";
    public double PricePerNight { get; set; }
    public double? PricePerPerson { get; set; }
    public int? MinNights { get; set; }
    public int? MaxNights { get; set; }
    public int? ArrivalDaysMask { get; set; }
    public List<ChannelNightRate> Nights { get; set; } = [];
}

public sealed class ChannelOfferRateSnapshot
{
    public string ChannelId { get; set; } = "";
    public string Currency { get; set; } = "EUR";
    public bool NeedsApproval { get; set; } = true;
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public List<ChannelRoomType> RoomTypes { get; set; } = [];
    public List<ChannelOfferRate> Offers { get; set; } = [];
}

public sealed class ChannelRoomRatePlans
{
    public string RoomId { get; set; } = "";
    public string RoomName { get; set; } = "";
    public List<ChannelTariffInfo> Tariffs { get; set; } = [];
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
