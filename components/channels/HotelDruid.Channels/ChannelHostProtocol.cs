using System.Text.Json;
using System.Text.Json.Serialization;

namespace HotelDruid.Channels;

/// <summary>
/// Typed JSON envelopes for hotel and hosted-agent WebSocket traffic.
/// State on the hosted agent changes only after an action event arrives.
/// </summary>
public static class ChannelHostEvents
{
    public const string AvailabilityPublished = "availability.published";
    public const string RatesPublished = "rates.published";
    public const string BookingMappingPublished = "booking.mapping.published";
    public const string BookingReportRequested = "booking.report.requested";
    public const string BookingReportProcessed = "booking.report.processed";
    public const string BookingStatePublished = "booking.state.published";
    public const string GoogleMappingPublished = "google.mapping.published";
    public const string GoogleStatePublished = "google.state.published";
    public const string ExpediaMappingPublished = "expedia.mapping.published";
    public const string ExpediaStatePublished = "expedia.state.published";
    public const string AirbnbMappingPublished = "airbnb.mapping.published";
    public const string AirbnbStatePublished = "airbnb.state.published";
    public const string ReservationRequested = "reservation.requested";
    public const string ReservationProcessed = "reservation.processed";
    public const string PendingPickup = "pending.pickup";
    public const string PendingAcked = "pending.acked";
    public const string Heartbeat = "heartbeat";
}

public static class ChannelHostStatus
{
    public const string Forwarded = "forwarded";
    public const string PendingAtAgent = "pending_at_agent";
    public const string Confirmed = "confirmed";
    public const string IncomingWaitingApproval = "incoming_waiting_approval";
    public const string ConflictWaitingList = "conflict_waiting_list";
    public const string Declined = "declined";
    public const string Cancelled = "cancelled";
    public const string HotelOffline = "hotel_offline";
}

public static class ChannelHostRoles
{
    public const string Hotel = "hotel";
    public const string Ota = "ota";
    public const string WebForm = "web-form";
}

public sealed class ChannelHostEnvelope
{
    public string Type { get; set; } = "";
    public string Id { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public JsonElement Payload { get; set; }
}

public sealed class ChannelHostRequestPayload
{
    public string RequestId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string RequestType { get; set; } = ChannelLimits.KindReservation;
    public string Event { get; set; } = ChannelLimits.EventNew;
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Notes { get; set; }
    public int Guests { get; set; } = 1;
    public string? OfferId { get; set; }
    public string? RoomTypeId { get; set; }
    public string? RoomId { get; set; }
    public string? GroupCode { get; set; }
    public string? GroupName { get; set; }
    public List<ChannelIncomingRoomStay> Rooms { get; set; } = [];
}

public sealed class ChannelHostBookingReport
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string BookingReference { get; set; } = "";
    public string? RoomReservationId { get; set; }
    public string Kind { get; set; } = ChannelLimits.ReportNoShow;
    public bool WaivedFees { get; set; }
}

public sealed class ChannelHostBookingReportResult
{
    public string Id { get; set; } = "";
    public string Status { get; set; } = ChannelLimits.ReportFailed;
    public string? Error { get; set; }
}

public sealed class ChannelHostActionResult
{
    public string RequestId { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ConfirmationCode { get; set; }
    public string? BookingReference { get; set; }
    public string? Arrival { get; set; }
    public string? Departure { get; set; }
    public string? BookingId { get; set; }
    public string? Note { get; set; }
}

public sealed class ChannelHostPendingPickup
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

public sealed class ChannelHostEncryptedBlob
{
    public string Alg { get; set; } = ChannelHostCrypto.Algorithm;
    public string WrappedKey { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Ciphertext { get; set; } = "";
    public string Tag { get; set; } = "";
}

public sealed class ChannelHostAvailabilityPublish
{
    public string ChannelId { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Hash { get; set; } = "";
    public int Version { get; set; }
    public ChannelAvailabilitySnapshot? Snapshot { get; set; }
}

public sealed class ChannelHostRatesPublish
{
    public string ChannelId { get; set; } = "";
    public string Hash { get; set; } = "";
    public int Version { get; set; }
    public List<ChannelOffer> Offers { get; set; } = [];
    public List<ChannelRoomRatePlans> RatePlans { get; set; } = [];
    public string Currency { get; set; } = "EUR";
    public bool NeedsApproval { get; set; } = true;
    public List<ChannelRoomType> RoomTypes { get; set; } = [];
    public List<ChannelOfferRate> OfferRates { get; set; } = [];
}

public static class ChannelHostJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static ChannelHostEnvelope Envelope(string type, object payload, string? id = null)
    {
        var json = JsonSerializer.SerializeToElement(payload, Options);
        return new ChannelHostEnvelope
        {
            Type = type,
            Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
            At = DateTimeOffset.UtcNow,
            Payload = json
        };
    }

    public static string Serialize(ChannelHostEnvelope envelope)
        => JsonSerializer.Serialize(envelope, Options);

    public static ChannelHostEnvelope? Deserialize(string json)
        => JsonSerializer.Deserialize<ChannelHostEnvelope>(json, Options);

    public static T? Payload<T>(ChannelHostEnvelope envelope)
        => envelope.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? default
            : envelope.Payload.Deserialize<T>(Options);
}
