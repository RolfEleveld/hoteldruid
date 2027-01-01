using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Pat;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class IntegrationEventsApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed record IdOnly(string Id);
    private static async Task<string> ReadIdAsync(HttpResponseMessage resp) => (await resp.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

    private sealed class MutableBillingClock(DateTime start) : IBillingClock
    {
        public DateTime UtcNow { get; set; } = start;
    }

    private sealed class FakeWebhookDispatcher : IWebhookDispatcher
    {
        public List<WebhookDispatchRequest> Received { get; } = [];
        public Func<WebhookDispatchRequest, WebhookDispatchResult> Handler { get; set; }
            = _ => new WebhookDispatchResult(true, 200, null);

        public Task<WebhookDispatchResult> DispatchAsync(WebhookDispatchRequest request, CancellationToken cancellationToken = default)
        {
            Received.Add(request);
            return Task.FromResult(Handler(request));
        }
    }

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private MutableBillingClock _clock = null!;
    private FakeWebhookDispatcher _webhooks = null!;
    private string _root = null!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        if (!string.IsNullOrWhiteSpace(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        await Task.CompletedTask;
    }

    private Task StartAsync(DateTime startUtc, bool enforceAccess = false)
    {
        _root = Path.Combine(Path.GetTempPath(), "hd-events-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_root);
        _clock = new MutableBillingClock(startUtc);
        _webhooks = new FakeWebhookDispatcher();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            if (enforceAccess)
            {
                builder.UseSetting("Identity:Provider", "oidc");
                builder.UseSetting("Identity:Issuer", "https://idp.test");
                builder.UseSetting("Identity:Audience", "hoteldruid");
            }
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(_clock);
                services.RemoveAll<IWebhookDispatcher>();
                services.AddSingleton<IWebhookDispatcher>(_webhooks);
            });
        });

        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task No_hosted_or_background_service_is_registered_for_integration_events()
    {
        await StartAsync(new DateTime(2027, 1, 1, 9, 0, 0, DateTimeKind.Utc));

        var hosted = _factory.Services.GetServices<IHostedService>()
            .Select(s => s.GetType().FullName ?? s.GetType().Name)
            .ToList();

        Assert.DoesNotContain(hosted, name =>
            name.Contains("Event", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PubSub", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Webhook", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Subscription", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Delivery", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Domain_actions_emit_events_and_since_query_supports_json_xml_and_csv()
    {
        await StartAsync(new DateTime(2027, 1, 1, 9, 0, 0, DateTimeKind.Utc));

        // Subscribe to all events via webhook (JSON)
        var subResp = await _client.PostAsJsonAsync("/api/events/subscriptions", new EventSubscriptionRequest(
            Name: "All Events Webhook",
            EventTypes: ["*"],
            DeliveryMode: "webhook",
            Format: "json",
            WebhookUrl: "https://hooks.example.test/all",
            Secret: "top-secret-key",
            Enabled: true));
        Assert.Equal(HttpStatusCode.Created, subResp.StatusCode);
        var sub = await subResp.Content.ReadFromJsonAsync<EventSubscriptionDto>(Json);
        Assert.NotNull(sub);
        Assert.True(sub!.HasSecret);

        // Create room + guest + booking
        var roomResp = await _client.PostAsJsonAsync("/api/rooms", new { Name = "E-101", Capacity = 2 });
        roomResp.EnsureSuccessStatusCode();
        var roomId = await ReadIdAsync(roomResp);

        var tariffResp = await _client.PostAsJsonAsync("/api/tariffs", new { Year = 2027, Name = "Rack E-101", ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        tariffResp.EnsureSuccessStatusCode();
        var tariffId = await ReadIdAsync(tariffResp);
        var assignResp = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariffId, TargetType = "Room", TargetId = roomId });
        assignResp.EnsureSuccessStatusCode();

        var clientResp = await _client.PostAsJsonAsync("/api/clients", new { FirstName = "Ada", LastName = "Lovelace", Email = "ada@example.test", Street = "Via Roma 1", City = "Milano", Country = "IT", PostalCode = "20100" });
        clientResp.EnsureSuccessStatusCode();
        var clientId = await ReadIdAsync(clientResp);

        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var bookingResp = await _client.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2027,
            RoomId = roomId,
            ClientId = clientId,
            ArrivalDate = "2027-01-10",
            DepartureDate = "2027-01-12",
            ExpectedGuestCount = 1,
            TariffPrice = 200m,
            Status = "Confirmed"
        });
        bookingResp.EnsureSuccessStatusCode();
        var bookingId = await ReadIdAsync(bookingResp);

        // Update booking -> booking.changed
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 5, 0, DateTimeKind.Utc);
        var putResp = await _client.PutAsJsonAsync($"/api/bookings/2027/{bookingId}", new
        {
            Id = bookingId,
            Year = 2027,
            RoomId = roomId,
            ClientId = clientId,
            ArrivalDate = "2027-01-10",
            DepartureDate = "2027-01-12",
            ExpectedGuestCount = 2,
            TariffPrice = 200m,
            Status = "Confirmed"
        });
        putResp.EnsureSuccessStatusCode();

        // Check in -> booking.checked_in
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 10, 0, DateTimeKind.Utc);
        var ciResp = await _client.PostAsJsonAsync($"/api/bookings/2027/{bookingId}/check-in", new
        {
            ActualArrivalDate = "2027-01-10",
            ActualGuestCount = 2
        });
        ciResp.EnsureSuccessStatusCode();

        // Take payment -> payment.recorded
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 15, 0, DateTimeKind.Utc);
        var payResp = await _client.PostAsJsonAsync($"/api/bookings/2027/{bookingId}/transactions", new
        {
            Type = "payment",
            Amount = 200m,
            Description = "Card payment",
            Method = "card"
        });
        payResp.EnsureSuccessStatusCode();

        // Issue invoice -> invoice.issued
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 20, 0, DateTimeKind.Utc);
        var draftResp = await _client.PostAsJsonAsync("/api/billing/documents/draft", new
        {
            BookingId = bookingId,
            Year = 2027,
            Type = "invoice"
        });
        draftResp.EnsureSuccessStatusCode();
        var docId = await ReadIdAsync(draftResp);
        var issueResp = await _client.PostAsJsonAsync($"/api/billing/documents/{docId}/issue", new { IssuedBy = "desk" });
        issueResp.EnsureSuccessStatusCode();

        // Check out -> booking.checked_out
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 25, 0, DateTimeKind.Utc);
        var coResp = await _client.PostAsJsonAsync($"/api/bookings/2027/{bookingId}/check-out", new
        {
            ActualDepartureDate = "2027-01-12"
        });
        coResp.EnsureSuccessStatusCode();

        // Create second booking and cancel it -> booking.cancelled
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 30, 0, DateTimeKind.Utc);
        var b2Resp = await _client.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2027,
            RoomId = roomId,
            ClientId = clientId,
            ArrivalDate = "2027-02-10",
            DepartureDate = "2027-02-12",
            ExpectedGuestCount = 1,
            TariffPrice = 100m,
            Status = "Confirmed"
        });
        b2Resp.EnsureSuccessStatusCode();
        var b2Id = await ReadIdAsync(b2Resp);
        var cancelResp = await _client.PostAsync($"/api/bookings/2027/{b2Id}/cancel", null);
        cancelResp.EnsureSuccessStatusCode();

        // GDPR erasure on a standalone guest -> privacy.guest_erased
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 35, 0, DateTimeKind.Utc);
        var eraseGuestResp = await _client.PostAsJsonAsync("/api/clients", new { FirstName = "Erase", LastName = "Me", Email = "erase@example.test" });
        eraseGuestResp.EnsureSuccessStatusCode();
        var eraseGuestId = await ReadIdAsync(eraseGuestResp);
        var eraseResp = await _client.PostAsJsonAsync($"/api/privacy/subjects/{eraseGuestId}/erase", new { Confirm = true, Reason = "GDPR test" });
        eraseResp.EnsureSuccessStatusCode();

        // Maintenance dry-run -> maintenance.completed
        _clock.UtcNow = new DateTime(2027, 1, 1, 10, 40, 0, DateTimeKind.Utc);
        var maintResp = await _client.PostAsJsonAsync("/api/maintenance/run", new { DryRun = true, Trigger = "test" });
        maintResp.EnsureSuccessStatusCode();

        // Verify all expected domain event types were delivered inline via webhook
        var deliveredTypes = _webhooks.Received.Select(r => r.EventType).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(IntegrationEventTypes.BookingCreated, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.BookingChanged, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.BookingCheckedIn, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.BookingCheckedOut, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.BookingCancelled, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.PaymentRecorded, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.InvoiceIssued, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.PrivacyGuestErased, deliveredTypes);
        Assert.Contains(IntegrationEventTypes.MaintenanceCompleted, deliveredTypes);

        // Pull query: since 10:14 UTC in JSON
        var jsonResp = await _client.GetAsync("/api/events?since=2027-01-01T10:14:00Z&format=json");
        jsonResp.EnsureSuccessStatusCode();
        Assert.Equal("application/json", jsonResp.Content.Headers.ContentType?.MediaType);
        using var jsonDoc = JsonDocument.Parse(await jsonResp.Content.ReadAsStringAsync());
        var jsonTypes = jsonDoc.RootElement.GetProperty("events").EnumerateArray()
            .Select(e => e.GetProperty("eventType").GetString()!)
            .ToList();
        Assert.DoesNotContain(IntegrationEventTypes.BookingChanged, jsonTypes);
        Assert.Contains(IntegrationEventTypes.PaymentRecorded, jsonTypes);
        Assert.Contains(IntegrationEventTypes.InvoiceIssued, jsonTypes);

        // Pull query: booking.* in XML
        var xmlResp = await _client.GetAsync("/api/events?type=booking.*&since=2027-01-01T09:59:00Z&format=xml");
        xmlResp.EnsureSuccessStatusCode();
        Assert.Equal("application/xml", xmlResp.Content.Headers.ContentType?.MediaType);
        var xdoc = XDocument.Parse(await xmlResp.Content.ReadAsStringAsync());
        Assert.Equal("events", xdoc.Root?.Name.LocalName);
        var xmlEventTypes = xdoc.Root!.Elements("event").Select(e => e.Element("eventType")!.Value).ToList();
        Assert.Contains(IntegrationEventTypes.BookingCreated, xmlEventTypes);
        Assert.Contains(IntegrationEventTypes.BookingCheckedOut, xmlEventTypes);
        Assert.DoesNotContain(IntegrationEventTypes.PaymentRecorded, xmlEventTypes);

        // Pull query: CSV format
        var csvResp = await _client.GetAsync("/api/events?type=invoice.issued&format=csv");
        csvResp.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", csvResp.Content.Headers.ContentType?.MediaType);
        var csvLines = (await csvResp.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(csvLines.Length >= 2);
        Assert.StartsWith("id,event_type,source,direction,occurred_at_utc,", csvLines[0]);
        Assert.Contains("invoice.issued", csvLines[1]);
    }

    [Fact]
    public async Task Inbound_event_is_stored_and_fanned_out_and_failed_webhook_recovers_on_one_shot_retry()
    {
        await StartAsync(new DateTime(2027, 1, 1, 11, 0, 0, DateTimeKind.Utc));

        // Fail initial webhook attempt with 503
        var shouldFail = true;
        _webhooks.Handler = _ => shouldFail
            ? new WebhookDispatchResult(false, 503, "HTTP 503: downstream unavailable")
            : new WebhookDispatchResult(true, 202, null);

        var subResp = await _client.PostAsJsonAsync("/api/events/subscriptions", new EventSubscriptionRequest(
            Name: "External ERP",
            EventTypes: ["external.inbound"],
            DeliveryMode: "webhook",
            Format: "xml",
            WebhookUrl: "https://erp.example.test/hook",
            Secret: "erp-secret",
            Enabled: true,
            MaxRetryAttempts: 3));
        Assert.Equal(HttpStatusCode.Created, subResp.StatusCode);
        var sub = await subResp.Content.ReadFromJsonAsync<EventSubscriptionDto>(Json);

        // Post inbound event
        var inboundResp = await _client.PostAsJsonAsync("/api/events/inbound", new InboundEventRequest(
            EventType: "external.inbound",
            Source: "pos-gateway",
            EntityType: "external_order",
            EntityId: "ord-42",
            CorrelationId: "corr-99",
            Payload: new Dictionary<string, object?> { ["amount"] = 75.50, ["currency"] = "EUR" }));
        Assert.Equal(HttpStatusCode.Created, inboundResp.StatusCode);
        var inbound = await inboundResp.Content.ReadFromJsonAsync<InboundEventResponse>(Json);
        Assert.NotNull(inbound);
        Assert.Equal(EventDirection.Inbound, inbound!.Event.Direction);
        Assert.Equal(1, inbound.DeliveriesTriggered);
        Assert.Equal(0, inbound.DeliveriesSucceeded);
        Assert.Equal(1, inbound.DeliveriesFailed);

        // Verify stored failed delivery
        var deliveries = await _client.GetFromJsonAsync<List<EventDeliveryDto>>($"/api/events/deliveries?subscriptionId={sub!.Id}&status=failed", Json);
        Assert.NotNull(deliveries);
        Assert.Single(deliveries!);
        Assert.Equal(1, deliveries![0].Attempts);
        Assert.Equal(503, deliveries[0].LastHttpStatus);

        // Dry-run retry evaluates without dispatching
        var dryResp = await _client.PostAsJsonAsync("/api/events/deliveries/retry", new RetryDeliveriesRequest(
            SubscriptionId: sub.Id,
            DryRun: true,
            Trigger: "test"));
        dryResp.EnsureSuccessStatusCode();
        var dryResult = await dryResp.Content.ReadFromJsonAsync<RetryDeliveriesResult>(Json);
        Assert.Equal(1, dryResult!.Evaluated);
        Assert.Equal(0, dryResult.Attempted);
        Assert.Single(_webhooks.Received);

        // Now downstream recovers; run one-shot retry
        shouldFail = false;
        _clock.UtcNow = new DateTime(2027, 1, 1, 11, 5, 0, DateTimeKind.Utc);
        var retryResp = await _client.PostAsJsonAsync("/api/events/deliveries/retry", new RetryDeliveriesRequest(
            SubscriptionId: sub.Id,
            DryRun: false,
            Trigger: "cron"));
        retryResp.EnsureSuccessStatusCode();
        var retryResult = await retryResp.Content.ReadFromJsonAsync<RetryDeliveriesResult>(Json);
        Assert.Equal(1, retryResult!.Attempted);
        Assert.Equal(1, retryResult.Delivered);
        Assert.Equal(0, retryResult.Failed);
        Assert.Equal(2, _webhooks.Received.Count);
        Assert.Contains("application/xml", _webhooks.Received[1].ContentType);

        // Re-running retry is now a no-op
        var secondRetry = await _client.PostAsJsonAsync("/api/events/deliveries/retry", new RetryDeliveriesRequest(SubscriptionId: sub.Id));
        var secondResult = await secondRetry.Content.ReadFromJsonAsync<RetryDeliveriesResult>(Json);
        Assert.Equal(0, secondResult!.Evaluated);
        Assert.Equal(0, secondResult.Attempted);
    }

    [Fact]
    public async Task AddOn_event_types_stay_hidden_while_disabled_and_appear_at_runtime_when_enabled()
    {
        await StartAsync(new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc));

        // Initially both FatturaPA and Channels are disabled
        var typesDisabled = await _client.GetFromJsonAsync<List<EventTypeDescriptor>>("/api/events/types", Json);
        Assert.NotNull(typesDisabled);
        Assert.DoesNotContain(typesDisabled!, t => t.AddOnId == "fatturapa");
        Assert.DoesNotContain(typesDisabled!, t => t.AddOnId == "channels");

        // Subscribing to a disabled add-on's event type is refused
        var badSub = await _client.PostAsJsonAsync("/api/events/subscriptions", new EventSubscriptionRequest(
            Name: "FatturaPA hook",
            EventTypes: [FatturaPaEventTypeContributor.XmlGenerated],
            DeliveryMode: "pull"));
        Assert.Equal(HttpStatusCode.BadRequest, badSub.StatusCode);

        // Enable FatturaPA with valid registration and enable Channels at runtime (no restart)
        var configStore = _factory.Services.GetRequiredService<ISystemConfigurationStore>();
        var cfg = await configStore.GetAsync() ?? new SystemConfiguration { Id = "system" };
        cfg.ChannelManagementAllowed = true;
        cfg.FatturaPa = new FatturaPaSettingsDto
        {
            Enabled = true,
            PartitaIva = "IT01234567897",
            SdiRegistrationId = "ABC1234",
            RegimeFiscale = "RF01"
        };
        await configStore.SaveAsync(cfg);

        var typesEnabled = await _client.GetFromJsonAsync<List<EventTypeDescriptor>>("/api/events/types", Json);
        Assert.NotNull(typesEnabled);
        Assert.Contains(typesEnabled!, t => t.EventType == FatturaPaEventTypeContributor.XmlGenerated && t.AddOnId == "fatturapa");
        Assert.Contains(typesEnabled!, t => t.EventType == ChannelEventTypeContributor.BookingReceived && t.AddOnId == "channels");

        // Subscribing to FatturaPA event type now succeeds
        var okSub = await _client.PostAsJsonAsync("/api/events/subscriptions", new EventSubscriptionRequest(
            Name: "FatturaPA hook",
            EventTypes: [FatturaPaEventTypeContributor.XmlGenerated],
            DeliveryMode: "pull"));
        Assert.Equal(HttpStatusCode.Created, okSub.StatusCode);
    }

    [Fact]
    public async Task Pat_auth_enforces_events_read_and_events_write_scopes()
    {
        await StartAsync(new DateTime(2027, 1, 1, 13, 0, 0, DateTimeKind.Utc), enforceAccess: true);

        // Enable PATs and mint Administrator PATs with events:read and events:write
        var configStore = _factory.Services.GetRequiredService<ISystemConfigurationStore>();
        var cfg = await configStore.GetAsync() ?? new SystemConfiguration { Id = "system" };
        cfg.PersonalAccessTokensAllowed = true;
        await configStore.SaveAsync(cfg);

        var accessDirectory = _factory.Services.GetRequiredService<AccessDirectory>();
        var resolvedAdmin = await accessDirectory.ObserveAsync(
            new CallerIdentity { Issuer = "https://idp.test", Subject = "admin-1", Username = "admin", Email = "admin@example.test", Kind = "person" },
            "/api/me", "GET", denied: false);
        var admin = new PatOwner
        {
            Id = resolvedAdmin.Principal.Id,
            Issuer = resolvedAdmin.Principal.Issuer,
            Subject = resolvedAdmin.Principal.Subject,
            Username = resolvedAdmin.Principal.Username,
            Kind = resolvedAdmin.Principal.Kind,
            Roles = resolvedAdmin.Roles.ToList()
        };

        var patService = _factory.Services.GetRequiredService<PatService>();
        var (readCreated, readErr) = await patService.CreateAsync(admin, new PatWriteRequest
        {
            Name = "Events Reader",
            Scopes = [PatScopes.Read("events")]
        });
        Assert.Null(readErr);
        var (writeCreated, writeErr) = await patService.CreateAsync(admin, new PatWriteRequest
        {
            Name = "Events Writer",
            Scopes = [PatScopes.Write("events")]
        });
        Assert.Null(writeErr);
        var readToken = readCreated!;
        var writeToken = writeCreated!;

        // Unauthenticated fails
        var anon = await _client.GetAsync("/api/events/types");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        static AuthenticationHeaderValue PatBasic(string token)
            => new("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(":" + token)));

        // Read PAT can GET /api/events/types and GET /api/events, cannot POST /api/events/subscriptions
        using var readReq = new HttpRequestMessage(HttpMethod.Get, "/api/events/types");
        readReq.Headers.Authorization = PatBasic(readToken.Token);
        var readOk = await _client.SendAsync(readReq);
        Assert.Equal(HttpStatusCode.OK, readOk.StatusCode);

        using var readWriteReq = new HttpRequestMessage(HttpMethod.Post, "/api/events/subscriptions")
        {
            Content = JsonContent.Create(new EventSubscriptionRequest("Should Fail", ["*"], "pull"))
        };
        readWriteReq.Headers.Authorization = PatBasic(readToken.Token);
        var readForbidden = await _client.SendAsync(readWriteReq);
        Assert.Equal(HttpStatusCode.Forbidden, readForbidden.StatusCode);

        // Write PAT can create subscriptions and query events
        using var writeReq = new HttpRequestMessage(HttpMethod.Post, "/api/events/subscriptions")
        {
            Content = JsonContent.Create(new EventSubscriptionRequest("PAT Pull", ["booking.*"], "pull"))
        };
        writeReq.Headers.Authorization = PatBasic(writeToken.Token);
        var writeOk = await _client.SendAsync(writeReq);
        Assert.Equal(HttpStatusCode.Created, writeOk.StatusCode);
    }
}
