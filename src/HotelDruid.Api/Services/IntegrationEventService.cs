using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed record WebhookDispatchRequest(
    string DeliveryId,
    string EventId,
    string EventType,
    string WebhookUrl,
    string ContentType,
    string Body,
    string? Secret,
    int Attempt);

public sealed record WebhookDispatchResult(
    bool Succeeded,
    int? StatusCode,
    string? Error);

public interface IWebhookDispatcher
{
    Task<WebhookDispatchResult> DispatchAsync(WebhookDispatchRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Outbound-only HTTP webhook dispatcher. Called inline at event publish time or during one-shot retry.
/// Uses no background threads or timers.
/// </summary>
public sealed class HttpWebhookDispatcher(IHttpClientFactory httpClientFactory) : IWebhookDispatcher
{
    public const string ClientName = "IntegrationWebhooks";

    public async Task<WebhookDispatchResult> DispatchAsync(WebhookDispatchRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var client = httpClientFactory.CreateClient(ClientName);
            using var message = new HttpRequestMessage(HttpMethod.Post, request.WebhookUrl);
            message.Headers.TryAddWithoutValidation("X-HotelDruid-Event-Id", request.EventId);
            message.Headers.TryAddWithoutValidation("X-HotelDruid-Event-Type", request.EventType);
            message.Headers.TryAddWithoutValidation("X-HotelDruid-Delivery-Id", request.DeliveryId);
            message.Headers.TryAddWithoutValidation("X-HotelDruid-Attempt", request.Attempt.ToString());

            if (!string.IsNullOrWhiteSpace(request.Secret))
            {
                var sig = ComputeHmacSha256(request.Secret, request.Body);
                message.Headers.TryAddWithoutValidation("X-HotelDruid-Signature", "sha256=" + sig);
            }

            var mediaType = request.ContentType.Split(';')[0].Trim();
            message.Content = new StringContent(request.Body, Encoding.UTF8, mediaType);

            using var response = await client.SendAsync(message, cancellationToken);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
                return new WebhookDispatchResult(true, status, null);

            var responseSnippet = await ReadSnippetAsync(response, cancellationToken);
            var error = string.IsNullOrWhiteSpace(responseSnippet)
                ? $"HTTP {status} ({response.ReasonPhrase})"
                : $"HTTP {status}: {responseSnippet}";
            return new WebhookDispatchResult(false, status, error);
        }
        catch (Exception ex)
        {
            return new WebhookDispatchResult(false, null, ex.Message);
        }
    }

    public static string ComputeHmacSha256(string secret, string payload)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var bodyBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, bodyBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<string> ReadSnippetAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            return text.Length > 200 ? text[..200] : text;
        }
        catch
        {
            return string.Empty;
        }
    }
}

public sealed class IntegrationEventStorage
{
    public string EventType { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Direction { get; set; } = EventDirection.Outbound;
    public DateTime OccurredAtUtc { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? CorrelationId { get; set; }
    public string? Actor { get; set; }
    public Dictionary<string, JsonElement>? Payload { get; set; }
}

public sealed class EventSubscriptionStorage
{
    public string Name { get; set; } = string.Empty;
    public List<string> EventTypes { get; set; } = [];
    public string DeliveryMode { get; set; } = EventDeliveryMode.Pull;
    public string Format { get; set; } = "json";
    public string? WebhookUrl { get; set; }
    public string? Secret { get; set; }
    public bool Enabled { get; set; } = true;
    public int MaxRetryAttempts { get; set; } = 5;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class EventDeliveryStorage
{
    public string EventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string SubscriptionId { get; set; } = string.Empty;
    public string SubscriptionName { get; set; } = string.Empty;
    public string WebhookUrl { get; set; } = string.Empty;
    public string Format { get; set; } = "json";
    public string Status { get; set; } = EventDeliveryStatus.Pending;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public int? LastHttpStatus { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }
}

/// <summary>
/// Event-driven publish/subscribe integration service backed entirely by file-based IKeyValueStore.
/// Zero timers, zero hosted services, zero polling loops: everything happens inline on action or via one-shot retry.
/// </summary>
public sealed class IntegrationEventService(
    IKeyValueStore store,
    IBillingClock clock,
    EventFormatterRegistry formatters,
    IEnumerable<IEventTypeContributor> contributors,
    IWebhookDispatcher webhookDispatcher) : IEventPublisher
{
    public const string EventsCollection = "integration_events";
    public const string SubscriptionsCollection = "event_subscriptions";
    public const string DeliveriesCollection = "event_deliveries";

    private readonly IReadOnlyList<IEventTypeContributor> _contributors = contributors.ToList();

    public IReadOnlyList<EventFormatDescriptor> ListFormats() => formatters.List();

    public IEventFormatter? ResolveFormatter(string? format) => formatters.Resolve(format);

    public async Task<IReadOnlyList<EventTypeDescriptor>> ListEventTypesAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<EventTypeDescriptor>(IntegrationEventTypes.Core);
        foreach (var contributor in _contributors)
        {
            if (await contributor.IsEnabledAsync(cancellationToken))
                result.AddRange(await contributor.GetEventTypesAsync(cancellationToken));
        }
        return result
            .OrderBy(t => t.Category, StringComparer.Ordinal)
            .ThenBy(t => t.EventType, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<EventPublishResult> PublishAsync(
        string eventType,
        string source,
        string? entityType = null,
        string? entityId = null,
        Dictionary<string, object?>? payload = null,
        string? actor = null,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedType = NormalizeEventType(eventType);
        var now = EnsureUtc(clock.UtcNow);
        var id = "evt_" + Guid.NewGuid().ToString("N")[..16];

        var stored = new IntegrationEventStorage
        {
            EventType = normalizedType,
            Source = string.IsNullOrWhiteSpace(source) ? "hoteldruid.core" : source.Trim(),
            Direction = EventDirection.Outbound,
            OccurredAtUtc = now,
            EntityType = CleanOptional(entityType),
            EntityId = CleanOptional(entityId),
            CorrelationId = CleanOptional(correlationId),
            Actor = CleanOptional(actor),
            Payload = ConvertPayloadToStorage(payload)
        };

        await store.PutAsync(EventsCollection, id, stored, indexKey: id);
        var dto = ToEventDto(id, stored);
        var deliveries = await DispatchToMatchingWebhooksAsync(dto, cancellationToken);
        return new EventPublishResult(dto, deliveries);
    }

    public async Task<InboundEventResponse> ReceiveInboundAsync(
        InboundEventRequest request,
        string? actor = null,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.EventType))
            throw new InvalidOperationException("EventType is required.");

        var normalizedType = NormalizeEventType(request.EventType);
        await EnsureNotDisabledAddOnEventTypeAsync(normalizedType, cancellationToken);

        var now = request.OccurredAtUtc.HasValue ? EnsureUtc(request.OccurredAtUtc.Value) : EnsureUtc(clock.UtcNow);
        var id = "evt_" + Guid.NewGuid().ToString("N")[..16];
        var source = string.IsNullOrWhiteSpace(request.Source) ? "inbound:external" : request.Source.Trim();

        var stored = new IntegrationEventStorage
        {
            EventType = normalizedType,
            Source = source,
            Direction = EventDirection.Inbound,
            OccurredAtUtc = now,
            EntityType = CleanOptional(request.EntityType),
            EntityId = CleanOptional(request.EntityId),
            CorrelationId = CleanOptional(request.CorrelationId),
            Actor = CleanOptional(actor),
            Payload = ConvertPayloadToStorage(request.Payload)
        };

        await store.PutAsync(EventsCollection, id, stored, indexKey: id);
        var dto = ToEventDto(id, stored);
        var deliveries = await DispatchToMatchingWebhooksAsync(dto, cancellationToken);

        return new InboundEventResponse(
            dto,
            DeliveriesTriggered: deliveries.Count,
            DeliveriesSucceeded: deliveries.Count(d => d.Status == EventDeliveryStatus.Delivered),
            DeliveriesFailed: deliveries.Count(d => d.Status is EventDeliveryStatus.Failed or EventDeliveryStatus.DeadLetter));
    }

    public async Task<IReadOnlyList<IntegrationEventDto>> QueryEventsAsync(
        string? type = null,
        DateTime? sinceUtc = null,
        DateTime? untilUtc = null,
        string? direction = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var cappedLimit = Math.Clamp(limit, 1, 1000);
        DateTime? since = sinceUtc.HasValue ? EnsureUtc(sinceUtc.Value) : null;
        DateTime? until = untilUtc.HasValue ? EnsureUtc(untilUtc.Value) : null;
        var typePattern = string.IsNullOrWhiteSpace(type) ? null : type.Trim().ToLowerInvariant();
        var dirFilter = string.IsNullOrWhiteSpace(direction) ? null : direction.Trim().ToLowerInvariant();

        var all = await ReadAllAsync<IntegrationEventStorage>(EventsCollection);
        var filtered = new List<IntegrationEventDto>();
        foreach (var (id, item) in all)
        {
            var occurred = EnsureUtc(item.OccurredAtUtc);
            if (since.HasValue && occurred < since.Value)
                continue;
            if (until.HasValue && occurred > until.Value)
                continue;
            if (dirFilter is not null && !string.Equals(item.Direction, dirFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            if (typePattern is not null && !MatchesEventType(item.EventType, typePattern))
                continue;
            filtered.Add(ToEventDto(id, item));
        }

        return filtered
            .OrderBy(e => e.OccurredAtUtc)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .Take(cappedLimit)
            .ToList();
    }

    public async Task<IntegrationEventDto?> GetEventAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var stored = await store.GetAsync<IntegrationEventStorage>(EventsCollection, id.Trim());
        return stored is null ? null : ToEventDto(id.Trim(), stored);
    }

    public async Task<IReadOnlyList<EventSubscriptionDto>> ListSubscriptionsAsync()
    {
        var all = await ReadAllAsync<EventSubscriptionStorage>(SubscriptionsCollection);
        return all
            .Select(kv => ToSubscriptionDto(kv.Key, kv.Value))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<EventSubscriptionDto?> GetSubscriptionAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var stored = await store.GetAsync<EventSubscriptionStorage>(SubscriptionsCollection, id.Trim());
        return stored is null ? null : ToSubscriptionDto(id.Trim(), stored);
    }

    public async Task<EventSubscriptionDto> CreateSubscriptionAsync(
        EventSubscriptionRequest request,
        CancellationToken cancellationToken = default)
    {
        var validated = await ValidateSubscriptionAsync(request, existingSecret: null, cancellationToken);
        var now = EnsureUtc(clock.UtcNow);
        validated.CreatedAtUtc = now;
        validated.UpdatedAtUtc = now;

        var id = "sub_" + Guid.NewGuid().ToString("N")[..12];
        await store.PutAsync(SubscriptionsCollection, id, validated, indexKey: id);
        return ToSubscriptionDto(id, validated);
    }

    public async Task<EventSubscriptionDto?> UpdateSubscriptionAsync(
        string id,
        EventSubscriptionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var key = id.Trim();
        var existing = await store.GetAsync<EventSubscriptionStorage>(SubscriptionsCollection, key);
        if (existing is null)
            return null;

        var validated = await ValidateSubscriptionAsync(request, existing.Secret, cancellationToken);
        validated.CreatedAtUtc = existing.CreatedAtUtc;
        validated.UpdatedAtUtc = EnsureUtc(clock.UtcNow);

        await store.UpdateAsync(SubscriptionsCollection, key, validated);
        return ToSubscriptionDto(key, validated);
    }

    public async Task<bool> DeleteSubscriptionAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        var key = id.Trim();
        if (!await store.ExistsAsync(SubscriptionsCollection, key))
            return false;
        await store.DeleteAsync(SubscriptionsCollection, key);
        return true;
    }

    public async Task<IReadOnlyList<EventDeliveryDto>> ListDeliveriesAsync(
        string? subscriptionId = null,
        string? eventId = null,
        string? status = null,
        int limit = 100)
    {
        var capped = Math.Clamp(limit, 1, 1000);
        var all = await ReadAllAsync<EventDeliveryStorage>(DeliveriesCollection);
        var query = all.Select(kv => ToDeliveryDto(kv.Key, kv.Value));

        if (!string.IsNullOrWhiteSpace(subscriptionId))
            query = query.Where(d => string.Equals(d.SubscriptionId, subscriptionId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(eventId))
            query = query.Where(d => string.Equals(d.EventId, eventId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(d => string.Equals(d.Status, status.Trim(), StringComparison.OrdinalIgnoreCase));

        return query
            .OrderByDescending(d => d.CreatedAtUtc)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .Take(capped)
            .ToList();
    }

    public async Task<RetryDeliveriesResult> RetryDeliveriesAsync(
        RetryDeliveriesRequest? request,
        CancellationToken cancellationToken = default)
    {
        var req = request ?? new RetryDeliveriesRequest();
        var now = EnsureUtc(clock.UtcNow);
        var trigger = string.IsNullOrWhiteSpace(req.Trigger) ? "api" : req.Trigger.Trim();
        var cappedLimit = Math.Clamp(req.Limit ?? 100, 1, 1000);

        var allDeliveries = await ReadAllAsync<EventDeliveryStorage>(DeliveriesCollection);
        var candidates = allDeliveries
            .Where(kv =>
            {
                if (!string.IsNullOrWhiteSpace(req.DeliveryId))
                    return string.Equals(kv.Key, req.DeliveryId.Trim(), StringComparison.OrdinalIgnoreCase)
                           && kv.Value.Status is EventDeliveryStatus.Failed or EventDeliveryStatus.Pending;

                if (!string.IsNullOrWhiteSpace(req.SubscriptionId)
                    && !string.Equals(kv.Value.SubscriptionId, req.SubscriptionId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return false;

                return kv.Value.Status == EventDeliveryStatus.Failed
                       && kv.Value.Attempts < kv.Value.MaxAttempts;
            })
            .OrderBy(kv => kv.Value.CreatedAtUtc)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(cappedLimit)
            .ToList();

        var evaluated = candidates.Count;
        if (req.DryRun)
        {
            return new RetryDeliveriesResult(
                DryRun: true,
                Trigger: trigger,
                ExecutedAtUtc: now,
                Evaluated: evaluated,
                Attempted: 0,
                Delivered: 0,
                Failed: 0,
                DeadLettered: 0,
                Deliveries: candidates.Select(kv => ToDeliveryDto(kv.Key, kv.Value)).ToList());
        }

        var attempted = 0;
        var delivered = 0;
        var failed = 0;
        var deadLettered = 0;
        var updatedDtos = new List<EventDeliveryDto>();

        foreach (var (deliveryId, delivery) in candidates)
        {
            var ev = await GetEventAsync(delivery.EventId);
            if (ev is null)
            {
                delivery.Attempts++;
                delivery.LastAttemptAtUtc = EnsureUtc(clock.UtcNow);
                delivery.LastError = "Referenced event no longer exists in storage.";
                delivery.Status = EventDeliveryStatus.DeadLetter;
                await store.UpdateAsync(DeliveriesCollection, deliveryId, delivery);
                attempted++;
                deadLettered++;
                updatedDtos.Add(ToDeliveryDto(deliveryId, delivery));
                continue;
            }

            var sub = await store.GetAsync<EventSubscriptionStorage>(SubscriptionsCollection, delivery.SubscriptionId);
            var secret = sub?.Secret;
            var url = !string.IsNullOrWhiteSpace(sub?.WebhookUrl) ? sub!.WebhookUrl! : delivery.WebhookUrl;
            var format = !string.IsNullOrWhiteSpace(sub?.Format) ? sub!.Format : delivery.Format;

            var dto = await ExecuteDeliveryAttemptAsync(deliveryId, delivery, ev, url, format, secret, cancellationToken);
            attempted++;
            if (dto.Status == EventDeliveryStatus.Delivered)
                delivered++;
            else if (dto.Status == EventDeliveryStatus.DeadLetter)
                deadLettered++;
            else
                failed++;
            updatedDtos.Add(dto);
        }

        return new RetryDeliveriesResult(
            DryRun: false,
            Trigger: trigger,
            ExecutedAtUtc: now,
            Evaluated: evaluated,
            Attempted: attempted,
            Delivered: delivered,
            Failed: failed,
            DeadLettered: deadLettered,
            Deliveries: updatedDtos);
    }

    private async Task<IReadOnlyList<EventDeliveryDto>> DispatchToMatchingWebhooksAsync(
        IntegrationEventDto ev,
        CancellationToken cancellationToken)
    {
        var subscriptions = await ReadAllAsync<EventSubscriptionStorage>(SubscriptionsCollection);
        var results = new List<EventDeliveryDto>();

        foreach (var (subId, sub) in subscriptions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!sub.Enabled)
                continue;
            if (!string.Equals(sub.DeliveryMode, EventDeliveryMode.Webhook, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(sub.WebhookUrl))
                continue;
            if (!SubscriptionMatches(sub, ev.EventType))
                continue;

            var deliveryId = "dlv_" + Guid.NewGuid().ToString("N")[..16];
            var delivery = new EventDeliveryStorage
            {
                EventId = ev.Id,
                EventType = ev.EventType,
                SubscriptionId = subId,
                SubscriptionName = sub.Name,
                WebhookUrl = sub.WebhookUrl!,
                Format = sub.Format,
                Status = EventDeliveryStatus.Pending,
                Attempts = 0,
                MaxAttempts = Math.Clamp(sub.MaxRetryAttempts, 1, 20),
                CreatedAtUtc = EnsureUtc(clock.UtcNow)
            };

            await store.PutAsync(DeliveriesCollection, deliveryId, delivery, indexKey: deliveryId);
            var outcome = await ExecuteDeliveryAttemptAsync(deliveryId, delivery, ev, sub.WebhookUrl!, sub.Format, sub.Secret, cancellationToken);
            results.Add(outcome);
        }

        return results;
    }

    private async Task<EventDeliveryDto> ExecuteDeliveryAttemptAsync(
        string deliveryId,
        EventDeliveryStorage delivery,
        IntegrationEventDto ev,
        string webhookUrl,
        string format,
        string? secret,
        CancellationToken cancellationToken)
    {
        var formatter = formatters.Resolve(format) ?? formatters.Resolve("json")!;
        var body = formatter.FormatSingle(ev);
        var attemptNumber = delivery.Attempts + 1;
        var attemptTime = EnsureUtc(clock.UtcNow);

        WebhookDispatchResult dispatchResult;
        try
        {
            dispatchResult = await webhookDispatcher.DispatchAsync(
                new WebhookDispatchRequest(
                    DeliveryId: deliveryId,
                    EventId: ev.Id,
                    EventType: ev.EventType,
                    WebhookUrl: webhookUrl,
                    ContentType: formatter.ContentType,
                    Body: body,
                    Secret: secret,
                    Attempt: attemptNumber),
                cancellationToken);
        }
        catch (Exception ex)
        {
            dispatchResult = new WebhookDispatchResult(false, null, ex.Message);
        }

        delivery.Attempts = attemptNumber;
        delivery.LastAttemptAtUtc = attemptTime;
        delivery.LastHttpStatus = dispatchResult.StatusCode;
        delivery.LastError = dispatchResult.Succeeded ? null : dispatchResult.Error;
        if (dispatchResult.Succeeded)
        {
            delivery.Status = EventDeliveryStatus.Delivered;
            delivery.DeliveredAtUtc = attemptTime;
        }
        else if (delivery.Attempts >= delivery.MaxAttempts)
        {
            delivery.Status = EventDeliveryStatus.DeadLetter;
        }
        else
        {
            delivery.Status = EventDeliveryStatus.Failed;
        }

        await store.UpdateAsync(DeliveriesCollection, deliveryId, delivery);
        return ToDeliveryDto(deliveryId, delivery);
    }

    private async Task<EventSubscriptionStorage> ValidateSubscriptionAsync(
        EventSubscriptionRequest request,
        string? existingSecret,
        CancellationToken cancellationToken)
    {
        if (request is null)
            throw new InvalidOperationException("Subscription payload is required.");
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new InvalidOperationException("Subscription name is required.");
        if (request.EventTypes is null || request.EventTypes.Count == 0)
            throw new InvalidOperationException("At least one event type is required.");
        if (!EventDeliveryMode.IsValid(request.DeliveryMode))
            throw new InvalidOperationException("DeliveryMode must be 'pull' or 'webhook'.");

        var mode = EventDeliveryMode.Normalize(request.DeliveryMode);
        var format = string.IsNullOrWhiteSpace(request.Format) ? "json" : request.Format.Trim().ToLowerInvariant();
        if (!formatters.IsSupported(format))
        {
            var supported = string.Join(", ", formatters.List().Select(f => f.Format));
            throw new InvalidOperationException($"Unsupported event format '{format}'. Supported formats: {supported}.");
        }

        string? webhookUrl = CleanOptional(request.WebhookUrl);
        if (mode == EventDeliveryMode.Webhook)
        {
            if (string.IsNullOrWhiteSpace(webhookUrl)
                || !Uri.TryCreate(webhookUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("Webhook subscriptions require a valid http:// or https:// WebhookUrl.");
            }
        }

        var normalizedTypes = new List<string>();
        foreach (var rawType in request.EventTypes)
        {
            if (string.IsNullOrWhiteSpace(rawType))
                continue;
            var t = NormalizeEventType(rawType);
            await EnsureNotDisabledAddOnEventTypeAsync(t, cancellationToken);
            if (!normalizedTypes.Contains(t, StringComparer.Ordinal))
                normalizedTypes.Add(t);
        }

        if (normalizedTypes.Count == 0)
            throw new InvalidOperationException("At least one non-empty event type is required.");

        var maxRetries = Math.Clamp(request.MaxRetryAttempts ?? 5, 1, 20);
        var secret = request.Secret is null ? existingSecret : CleanOptional(request.Secret);

        return new EventSubscriptionStorage
        {
            Name = request.Name.Trim(),
            EventTypes = normalizedTypes,
            DeliveryMode = mode,
            Format = format,
            WebhookUrl = webhookUrl,
            Secret = secret,
            Enabled = request.Enabled,
            MaxRetryAttempts = maxRetries
        };
    }

    private async Task EnsureNotDisabledAddOnEventTypeAsync(string eventType, CancellationToken cancellationToken)
    {
        if (eventType == "*")
            return;

        foreach (var contributor in _contributors)
        {
            if (await contributor.IsEnabledAsync(cancellationToken))
                continue;
            var owned = await contributor.GetEventTypesAsync(cancellationToken);
            foreach (var desc in owned)
            {
                if (MatchesEventType(desc.EventType, eventType) || string.Equals(desc.EventType, eventType, StringComparison.OrdinalIgnoreCase))
                {
                    if (eventType == "*" || eventType.EndsWith(".*", StringComparison.Ordinal))
                    {
                        var prefix = eventType[..^1];
                        if (desc.EventType.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Event type '{eventType}' belongs to disabled add-on '{contributor.AddOnId}'. Enable the add-on first.");
                    }
                    else
                    {
                        throw new InvalidOperationException($"Event type '{eventType}' belongs to disabled add-on '{contributor.AddOnId}'. Enable the add-on first.");
                    }
                }
            }
        }
    }

    public static bool SubscriptionMatches(EventSubscriptionStorage sub, string eventType)
        => sub.EventTypes.Any(pattern => MatchesEventType(eventType, pattern));

    public static bool MatchesEventType(string eventType, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;
        var p = pattern.Trim();
        if (p == "*")
            return true;
        if (p.EndsWith(".*", StringComparison.Ordinal))
            return eventType.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase);
        return string.Equals(eventType, p, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<Dictionary<string, T>> ReadAllAsync<T>(string collection) where T : class
    {
        var index = await store.GetIndexAsync(collection);
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var id in index.Values.Distinct(StringComparer.Ordinal))
        {
            var item = await store.GetAsync<T>(collection, id);
            if (item is not null)
                result[id] = item;
        }
        return result;
    }

    private static IntegrationEventDto ToEventDto(string id, IntegrationEventStorage s)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (s.Payload is not null)
        {
            foreach (var (key, elem) in s.Payload)
                payload[key] = ConvertJsonElement(elem);
        }

        return new IntegrationEventDto(
            Id: id,
            EventType: s.EventType,
            Source: s.Source,
            Direction: s.Direction,
            OccurredAtUtc: EnsureUtc(s.OccurredAtUtc),
            EntityType: s.EntityType,
            EntityId: s.EntityId,
            CorrelationId: s.CorrelationId,
            Actor: s.Actor,
            Payload: payload);
    }

    private static EventSubscriptionDto ToSubscriptionDto(string id, EventSubscriptionStorage s)
        => new(
            Id: id,
            Name: s.Name,
            EventTypes: s.EventTypes.ToList(),
            DeliveryMode: s.DeliveryMode,
            Format: s.Format,
            WebhookUrl: s.WebhookUrl,
            HasSecret: !string.IsNullOrWhiteSpace(s.Secret),
            Enabled: s.Enabled,
            MaxRetryAttempts: s.MaxRetryAttempts,
            CreatedAtUtc: EnsureUtc(s.CreatedAtUtc),
            UpdatedAtUtc: EnsureUtc(s.UpdatedAtUtc));

    private static EventDeliveryDto ToDeliveryDto(string id, EventDeliveryStorage s)
        => new(
            Id: id,
            EventId: s.EventId,
            EventType: s.EventType,
            SubscriptionId: s.SubscriptionId,
            SubscriptionName: s.SubscriptionName,
            WebhookUrl: s.WebhookUrl,
            Format: s.Format,
            Status: s.Status,
            Attempts: s.Attempts,
            MaxAttempts: s.MaxAttempts,
            LastHttpStatus: s.LastHttpStatus,
            LastError: s.LastError,
            CreatedAtUtc: EnsureUtc(s.CreatedAtUtc),
            LastAttemptAtUtc: s.LastAttemptAtUtc.HasValue ? EnsureUtc(s.LastAttemptAtUtc.Value) : null,
            DeliveredAtUtc: s.DeliveredAtUtc.HasValue ? EnsureUtc(s.DeliveredAtUtc.Value) : null);

    private static Dictionary<string, JsonElement>? ConvertPayloadToStorage(Dictionary<string, object?>? payload)
    {
        if (payload is null || payload.Count == 0)
            return null;
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in payload)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;
            dict[key.Trim()] = value is JsonElement je
                ? je.Clone()
                : JsonSerializer.SerializeToElement(value);
        }
        return dict;
    }

    private static object? ConvertJsonElement(JsonElement elem) => elem.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => elem.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => elem.TryGetInt64(out var l) ? l : elem.GetDecimal(),
        _ => elem.Clone()
    };

    private static string NormalizeEventType(string eventType)
        => eventType.Trim().ToLowerInvariant();

    private static string? CleanOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateTime EnsureUtc(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };
}
