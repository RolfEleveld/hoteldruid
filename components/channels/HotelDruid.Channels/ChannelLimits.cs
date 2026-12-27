namespace HotelDruid.Channels;

public static class ChannelLimits
{
    public const string ChannelsCollection = "channels";
    public const string AgentCollection = "channel_agent";
    public const string KeysCollection = "channel_keys";
    public const string DeliveriesCollection = "channel_deliveries";
    public const string StandInCollection = "channel_standin";
    public const string RoomTypesCollection = "channel_room_types";
    public const string OffersCollection = "channel_offers";
    public const string SetsCollection = "channel_sets";
    public const string AvailabilityCollection = "channel_availability";
    public const string BookingMappingCollection = "channel_booking_mapping";
    public const string BookingMappingKey = "booking";
    public const string BookingReportsCollection = "channel_booking_reports";
    public const string BookingStateCollection = "channel_booking_state";
    public const string BookingStateKey = "booking";
    public const string GoogleMappingCollection = "channel_google_mapping";
    public const string GoogleMappingKey = "google";
    public const string GoogleStateCollection = "channel_google_state";
    public const string GoogleStateKey = "google";
    public const string ExpediaMappingCollection = "channel_expedia_mapping";
    public const string ExpediaMappingKey = "expedia";
    public const string ExpediaStateCollection = "channel_expedia_state";
    public const string ExpediaStateKey = "expedia";
    public const string AirbnbMappingCollection = "channel_airbnb_mapping";
    public const string AirbnbMappingKey = "airbnb";
    public const string AirbnbStateCollection = "channel_airbnb_state";
    public const string AirbnbStateKey = "airbnb";
    public const string ReportNoShow = "no_show";
    public const string ReportInvalidCard = "invalid_card";
    public const string ReportPending = "pending";
    public const string ReportSent = "sent";
    public const string ReportDryRun = "dry_run";
    public const string ReportFailed = "failed";
    /// <summary>
    /// Payment-detail exchange with an OTA stays off. The Booking.com connector
    /// is prepared for those fields, and the desk cannot turn this on.
    /// </summary>
    public const bool ExchangeOtaPaymentDetails = false;
    public const string KindReservation = "reservation";
    public const string KindBooking = "booking";
    public const string EventNew = "new";
    public const string EventModified = "modified";
    public const string EventCancelled = "cancelled";
    public const string StatusQueued = "queued";
    public const string StatusDelivered = "delivered";
    public const string StatusReceived = "received";
    public const string StatusWaiting = "waiting";
    public const string StatusConfirmed = "confirmed";
    public const string StatusConflict = "conflict";
    public const string StatusDuplicate = "duplicate";
    public const string StatusCancelled = "cancelled";
    public const int AvailabilityHorizonDays = 90;
    public const int MaxAvailabilityHorizonDays = 730;
    public const int MaxAvailabilityNights = 730;
    public const string HostedTokenFileName = "hosted.token";
    public const string HostedKeyFileName = "hosted.snapshot";
    public const string AgentSettingsKey = "settings";
    public const string AgentStateKey = "state";
    public const string HotelKeyId = "hotel";
    public const string StandInChannelId = "stand-in";
    public const string StandInConnector = "stand-in";
    public const string BookingConnector = "booking.com";
    public const string GoogleConnector = "google";
    public const string ExpediaConnector = "expedia";
    public const string AirbnbConnector = "airbnb";
    public const string WebsiteConnector = "website";
    public const string WebsiteChannelId = "website";
    public const string CustomConnector = "custom";
    public const string AuthServiceAccount = "service-account";
    public const string AuthPat = "pat";
    public const string AgentHeader = "X-HotelDruid-Channel-Agent";
    public const string AgentHeaderValue = "local";
    public const string DefaultHotelUrl = "http://127.0.0.1:5001";
    public const string PatFileName = "agent.pat";
}
