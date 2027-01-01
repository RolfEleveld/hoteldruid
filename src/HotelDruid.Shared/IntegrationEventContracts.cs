using System.Text.Json.Serialization;

namespace HotelDruid.Shared;

public static class IntegrationEventTypes
{
    public const string BookingCreated = "booking.created";
    public const string BookingChanged = "booking.changed";
    public const string BookingCancelled = "booking.cancelled";
    public const string BookingCheckedIn = "booking.checked_in";
    public const string BookingCheckedOut = "booking.checked_out";
    public const string PaymentRecorded = "payment.recorded";
    public const string InvoiceIssued = "invoice.issued";
    public const string PrivacyGuestErased = "privacy.guest_erased";
    public const string MaintenanceCompleted = "maintenance.completed";
    public const string ExternalInbound = "external.inbound";

    public static readonly IReadOnlyList<EventTypeDescriptor> Core =
    [
        new(BookingCreated, "bookings", "Emitted when a new booking is created."),
        new(BookingChanged, "bookings", "Emitted when an existing booking is updated, moved, or confirmed."),
        new(BookingCancelled, "bookings", "Emitted when a booking is cancelled, declined, or deleted."),
        new(BookingCheckedIn, "bookings", "Emitted when a guest checks in to a booking."),
        new(BookingCheckedOut, "bookings", "Emitted when a guest checks out of a booking."),
        new(PaymentRecorded, "money", "Emitted when a booking payment, deposit, or refund is recorded."),
        new(InvoiceIssued, "billing", "Emitted when an invoice, credit note, or billing document is issued."),
        new(PrivacyGuestErased, "privacy", "Emitted when a guest subject is anonymized via GDPR erasure."),
        new(MaintenanceCompleted, "maintenance", "Emitted when a data maintenance / retention run completes."),
        new(ExternalInbound, "inbound", "Generic inbound event submitted by an external integration.")
    ];
}

public static class EventDirection
{
    public const string Outbound = "outbound";
    public const string Inbound = "inbound";
}

public static class EventDeliveryMode
{
    public const string Pull = "pull";
    public const string Webhook = "webhook";

    public static bool IsValid(string? mode)
        => string.Equals(mode, Pull, StringComparison.OrdinalIgnoreCase)
           || string.Equals(mode, Webhook, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? mode)
        => string.Equals(mode?.Trim(), Webhook, StringComparison.OrdinalIgnoreCase) ? Webhook : Pull;
}

public static class EventDeliveryStatus
{
    public const string Pending = "pending";
    public const string Delivered = "delivered";
    public const string Failed = "failed";
    public const string DeadLetter = "dead_letter";
}

public sealed record EventTypeDescriptor(
    string EventType,
    string Category,
    string Description,
    string? AddOnId = null);

public sealed record EventFormatDescriptor(
    string Format,
    string ContentType,
    string Description);

/// <summary>
/// Optional add-on contributor for integration event types.
/// Follows the add-on principle: inactive add-ons contribute no event types until enabled.
/// </summary>
public interface IEventTypeContributor
{
    string AddOnId { get; }
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EventTypeDescriptor>> GetEventTypesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Pluggable serializer for integration events (JSON, XML, CSV, or future standard/compliance formats).
/// </summary>
public interface IEventFormatter
{
    string Format { get; }
    string ContentType { get; }
    string Description { get; }
    string FormatSingle(IntegrationEventDto ev);
    string FormatBatch(IReadOnlyList<IntegrationEventDto> events);
}

public sealed record IntegrationEventDto(
    string Id,
    string EventType,
    string Source,
    string Direction,
    DateTime OccurredAtUtc,
    string? EntityType,
    string? EntityId,
    string? CorrelationId,
    string? Actor,
    Dictionary<string, object?> Payload);

public sealed record EventSubscriptionDto(
    string Id,
    string Name,
    IReadOnlyList<string> EventTypes,
    string DeliveryMode,
    string Format,
    string? WebhookUrl,
    bool HasSecret,
    bool Enabled,
    int MaxRetryAttempts,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record EventSubscriptionRequest(
    string Name,
    IReadOnlyList<string> EventTypes,
    string DeliveryMode = EventDeliveryMode.Pull,
    string Format = "json",
    string? WebhookUrl = null,
    string? Secret = null,
    bool Enabled = true,
    int? MaxRetryAttempts = null);

public sealed record EventDeliveryDto(
    string Id,
    string EventId,
    string EventType,
    string SubscriptionId,
    string SubscriptionName,
    string WebhookUrl,
    string Format,
    string Status,
    int Attempts,
    int MaxAttempts,
    int? LastHttpStatus,
    string? LastError,
    DateTime CreatedAtUtc,
    DateTime? LastAttemptAtUtc,
    DateTime? DeliveredAtUtc);

public sealed record InboundEventRequest(
    string EventType,
    string? Source = null,
    string? EntityType = null,
    string? EntityId = null,
    string? CorrelationId = null,
    DateTime? OccurredAtUtc = null,
    Dictionary<string, object?>? Payload = null);

public sealed record InboundEventResponse(
    IntegrationEventDto Event,
    int DeliveriesTriggered,
    int DeliveriesSucceeded,
    int DeliveriesFailed);

public sealed record RetryDeliveriesRequest(
    string? SubscriptionId = null,
    string? DeliveryId = null,
    int? Limit = null,
    bool DryRun = false,
    string? Trigger = null);

public sealed record RetryDeliveriesResult(
    bool DryRun,
    string Trigger,
    DateTime ExecutedAtUtc,
    int Evaluated,
    int Attempted,
    int Delivered,
    int Failed,
    int DeadLettered,
    IReadOnlyList<EventDeliveryDto> Deliveries);

public sealed record EventPublishResult(
    IntegrationEventDto Event,
    IReadOnlyList<EventDeliveryDto> Deliveries);

/// <summary>
/// Event-driven publisher called inline by domain actions.
/// Stores the event and runs inline outbound webhook deliveries with no background loops or timers.
/// </summary>
public interface IEventPublisher
{
    Task<EventPublishResult> PublishAsync(
        string eventType,
        string source,
        string? entityType = null,
        string? entityId = null,
        Dictionary<string, object?>? payload = null,
        string? actor = null,
        string? correlationId = null,
        CancellationToken cancellationToken = default);
}
