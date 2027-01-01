using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Api.Tests.Integration;

public sealed partial class PrivacyApiTests
{
    private static Task StorePrivacyEventAsync(IKeyValueStore store, string id, string type,
        string? entityType, string? entityId, object payload)
        => store.PutAsync(IntegrationEventService.EventsCollection, id, new IntegrationEventStorage
        {
            EventType = type,
            Source = "test",
            Direction = EventDirection.Inbound,
            OccurredAtUtc = new DateTime(2026, 6, 6, 9, 30, 0, DateTimeKind.Utc),
            EntityType = entityType,
            EntityId = entityId,
            CorrelationId = "corr_" + id,
            Actor = "desk",
            Payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(payload))
        }, indexKey: id);

    private static async Task<IntegrationEventStorage> LoadPrivacyEventAsync(IKeyValueStore store, string id)
        => (await store.GetAsync<IntegrationEventStorage>(IntegrationEventService.EventsCollection, id))!;

    [Fact]
    public async Task Erase_scrubs_direct_and_booking_related_integration_events_preserving_envelope_and_other_guests()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        var (clientId, bookingId, invoiceId) = await SeedGuestWithStayInvoiceAndRegistrationAsync(
            firstName: "Elena", lastName: "Rossi", email: "elena.rossi@example.test",
            phone: "+41791234567", documentNumber: "AA9988776", street: "Via Verdi 12");
        var other = await PostAsync<IdName>("/api/clients", new
        {
            FirstName = "Marco", LastName = "Bianchi", Email = "marco.bianchi@example.test"
        });
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();

        await StorePrivacyEventAsync(store, "evt_direct", "external.inbound", "client", clientId, new
        {
            guestName = "Elena Rossi",
            email = "elena.rossi@example.test",
            phone = (string?)null,
            address = "",
            dateOfBirth = "1980-02-03",
            custom = new[] { "Arrived with Elena Rossi", "second contact unknown@example.test" },
            status = "active"
        });
        await StorePrivacyEventAsync(store, "evt_booking", IntegrationEventTypes.BookingChanged, null, null, new
        {
            bookingId,
            amount = 240,
            status = "CheckedOut",
            notes = "Needs a quiet room",
            reference = "BANK-PRIVATE-123",
            room = new { name = "Room 101" },
            guest = new { clientId, firstName = "Elena", lastName = "Rossi", documentNumber = "AA9988776" },
            companions = new object[]
            {
                new { clientId = other.Id, firstName = "Marco", email = "marco.bianchi@example.test" }
            }
        });
        await StorePrivacyEventAsync(store, "evt_invoice", IntegrationEventTypes.InvoiceIssued, "billing_document", invoiceId, new
        {
            documentId = invoiceId,
            documentNumber = "INV-2026-001",
            grossTotal = 250,
            payer = new { name = "Elena Rossi", city = "Lugano" }
        });

        await store.PutAsync("cancelled_bookings", "cancel_privacy", new CancelledBookingStorageModel
        {
            Year = 2026, ClientId = clientId, BookingId = "bk_cancelled_privacy",
            ArrivalDate = new DateOnly(2026, 5, 1), DepartureDate = new DateOnly(2026, 5, 3),
            CancelledAt = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), Status = "Cancelled"
        });
        await StorePrivacyEventAsync(store, "evt_cancelled", IntegrationEventTypes.BookingCancelled, "booking", "bk_cancelled_privacy",
            new { bookingId = "bk_cancelled_privacy", notes = "Private cancellation" });
        await StorePrivacyEventAsync(store, "evt_other", IntegrationEventTypes.BookingCreated, "booking", "bk_other",
            new { bookingId = "bk_other", clientId = other.Id, guestName = "Marco Bianchi", email = "marco.bianchi@example.test" });

        await store.PutAsync(IntegrationEventService.DeliveriesCollection, "dlv_privacy", new EventDeliveryStorage
        {
            EventId = "evt_direct", EventType = "external.inbound", SubscriptionId = "sub_privacy",
            Status = EventDeliveryStatus.Failed, Attempts = 2, LastHttpStatus = 400,
            LastError = "HTTP 400: rejected Elena Rossi",
            CreatedAtUtc = new DateTime(2026, 6, 6, 9, 31, 0, DateTimeKind.Utc)
        });
        await store.PutAsync(IntegrationEventService.DeliveriesCollection, "dlv_other", new EventDeliveryStorage
        {
            EventId = "evt_other", SubscriptionId = "sub_privacy", Status = EventDeliveryStatus.Failed,
            LastError = "HTTP 400: rejected Marco Bianchi"
        });

        var affected = new[] { "evt_direct", "evt_booking", "evt_invoice", "evt_cancelled" };
        var before = new Dictionary<string, string>();
        foreach (var id in affected.Concat(new[] { "evt_other" }))
            before[id] = JsonSerializer.Serialize(await LoadPrivacyEventAsync(store, id));

        var events = _factory.Services.GetRequiredService<IntegrationEventService>();
        var since = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var queryBefore = await events.QueryEventsAsync(sinceUtc: since, limit: 1000);

        var unconfirmed = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new PrivacyEraseRequest(Confirm: false));
        Assert.False(unconfirmed.IsSuccessStatusCode);

        var preview = (await _client.GetFromJsonAsync<PrivacyErasePreviewDto>($"/api/privacy/subjects/client:{clientId}/erase/preview", Json))!;
        foreach (var id in affected)
            Assert.Contains(preview.Items, i => i.Collection == IntegrationEventService.EventsCollection && i.RecordId == id && i.Action == PrivacyEraseAction.Anonymize);
        Assert.DoesNotContain(preview.Items, i => i.Collection == IntegrationEventService.EventsCollection && i.RecordId == "evt_other");

        var map = (await _client.GetFromJsonAsync<PrivacyDataMapDto>($"/api/privacy/subjects/client:{clientId}/data-map", Json))!;
        Assert.Contains(map.Locations, l => l.Collection == IntegrationEventService.EventsCollection && l.RecordId == "evt_booking");
        foreach (var id in before.Keys)
            Assert.Equal(before[id], JsonSerializer.Serialize(await LoadPrivacyEventAsync(store, id)));

        var response = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var erased = (await response.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json))!;
        var marker = AnonymousGuest.Format(AnonymousGuest.Reference(clientId));

        foreach (var id in affected)
        {
            Assert.Contains(erased.Items, i => i.Collection == IntegrationEventService.EventsCollection && i.RecordId == id && i.Action == PrivacyEraseAction.Anonymize);
            var original = JsonSerializer.Deserialize<IntegrationEventStorage>(before[id])!;
            var current = await LoadPrivacyEventAsync(store, id);
            Assert.NotNull(current);
            var currentEnvelope = JsonSerializer.Deserialize<IntegrationEventStorage>(JsonSerializer.Serialize(current))!;
            currentEnvelope.Payload = original.Payload;
            Assert.Equal(before[id], JsonSerializer.Serialize(currentEnvelope));
            var payload = JsonSerializer.Serialize(current.Payload);
            foreach (var personal in new[] { "Elena", "Rossi", "elena.rossi@example.test", "AA9988776", "BANK-PRIVATE-123", "Private cancellation", "unknown@example.test" })
                Assert.DoesNotContain(personal, payload);
        }

        var direct = (await LoadPrivacyEventAsync(store, "evt_direct")).Payload!;
        Assert.Equal(marker, direct["guestName"].GetString());
        Assert.Equal(marker, direct["email"].GetString());
        Assert.Equal(marker, direct["dateOfBirth"].GetString());
        Assert.Equal(JsonValueKind.Null, direct["phone"].ValueKind);
        Assert.Equal("", direct["address"].GetString());
        Assert.Equal("Arrived with " + marker, direct["custom"][0].GetString());
        Assert.Equal("active", direct["status"].GetString());

        var booking = (await LoadPrivacyEventAsync(store, "evt_booking")).Payload!;
        Assert.Equal(bookingId, booking["bookingId"].GetString());
        Assert.Equal(240, booking["amount"].GetInt32());
        Assert.Equal("CheckedOut", booking["status"].GetString());
        Assert.Equal(marker, booking["notes"].GetString());
        Assert.Equal(marker, booking["guest"].GetProperty("firstName").GetString());
        Assert.Equal(clientId, booking["guest"].GetProperty("clientId").GetString());
        Assert.Equal("Room 101", booking["room"].GetProperty("name").GetString());
        Assert.Equal("Marco", booking["companions"][0].GetProperty("firstName").GetString());
        Assert.Equal("marco.bianchi@example.test", booking["companions"][0].GetProperty("email").GetString());

        var invoice = (await LoadPrivacyEventAsync(store, "evt_invoice")).Payload!;
        Assert.Equal("INV-2026-001", invoice["documentNumber"].GetString());
        Assert.Equal(250, invoice["grossTotal"].GetInt32());
        Assert.Equal(marker, invoice["payer"].GetProperty("name").GetString());

        Assert.Equal(before["evt_other"], JsonSerializer.Serialize(await LoadPrivacyEventAsync(store, "evt_other")));
        var delivery = (await store.GetAsync<EventDeliveryStorage>(IntegrationEventService.DeliveriesCollection, "dlv_privacy"))!;
        Assert.Equal(marker, delivery.LastError);
        Assert.Equal("evt_direct", delivery.EventId);
        Assert.Equal(EventDeliveryStatus.Failed, delivery.Status);
        Assert.Equal(2, delivery.Attempts);
        Assert.Equal("HTTP 400: rejected Marco Bianchi",
            (await store.GetAsync<EventDeliveryStorage>(IntegrationEventService.DeliveriesCollection, "dlv_other"))!.LastError);

        var queryAfter = await events.QueryEventsAsync(sinceUtc: since, limit: 1000);
        var oldIds = queryBefore.Select(e => e.Id).ToHashSet();
        var added = Assert.Single(queryAfter, e => !oldIds.Contains(e.Id));
        Assert.Equal(IntegrationEventTypes.PrivacyGuestErased, added.EventType);
        Assert.Equal(
            queryBefore.Select(e => (e.Id, e.EventType, e.OccurredAtUtc)),
            queryAfter.Where(e => e.Id != added.Id).Select(e => (e.Id, e.EventType, e.OccurredAtUtc)));

        var coreBookingEvent = Assert.Single(queryAfter, e => e.EventType == IntegrationEventTypes.BookingCreated && e.EntityId == bookingId);
        Assert.Equal(clientId, coreBookingEvent.Payload["clientId"]?.ToString());

        var storedAfter = JsonSerializer.Serialize(await Task.WhenAll(affected.Select(id => LoadPrivacyEventAsync(store, id))));
        var repeatResponse = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.Equal(HttpStatusCode.OK, repeatResponse.StatusCode);
        var repeat = (await repeatResponse.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json))!;
        Assert.True(repeat.IdempotentNoOp);
        Assert.All(repeat.Items.Where(i => i.Collection == IntegrationEventService.EventsCollection),
            i => Assert.Equal(PrivacyEraseAction.AlreadyErased, i.Action));
        Assert.Equal(storedAfter, JsonSerializer.Serialize(await Task.WhenAll(affected.Select(id => LoadPrivacyEventAsync(store, id)))));
    }

    [Fact]
    public async Task Erase_scrubs_event_found_by_guest_payload_or_email_and_respects_active_stay_hold()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var solo = await PostAsync<IdName>("/api/clients", new { FirstName = "Anna", LastName = "Keller", Email = "anna.keller@example.test" });
        await StorePrivacyEventAsync(store, "evt_nested", "external.inbound", null, null,
            new { nested = new { clientId = solo.Id, mobile = "+41790000000" } });
        await StorePrivacyEventAsync(store, "evt_email", "external.inbound", null, null,
            new { sender = "anna.keller@example.test", summary = "Anna Keller" });
        await StorePrivacyEventAsync(store, "evt_structural", IntegrationEventTypes.BookingCreated, "client", solo.Id,
            new { clientId = solo.Id, status = "active" });

        var first = await PostAsync<PrivacyEraseResultDto>($"/api/privacy/subjects/client:{solo.Id}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.Contains(first.Items, i => i.RecordId == "evt_nested" && i.Action == PrivacyEraseAction.Anonymize);
        var marker = AnonymousGuest.Format(AnonymousGuest.Reference(solo.Id));
        Assert.Equal(marker, (await LoadPrivacyEventAsync(store, "evt_nested")).Payload!["nested"].GetProperty("mobile").GetString());
        var byEmail = (await LoadPrivacyEventAsync(store, "evt_email")).Payload!;
        Assert.Equal(marker, byEmail["sender"].GetString());
        Assert.Equal(marker, byEmail["summary"].GetString());
        Assert.Contains(first.Items, i => i.RecordId == "evt_structural" && i.Action == PrivacyEraseAction.AlreadyErased);

        var active = await PostAsync<IdName>("/api/clients", new { FirstName = "Luca", LastName = "Futuro", Email = "luca@example.test" });
        await store.PutAsync("bookings", "bk_active_privacy", new BookingStorageModel
        {
            Year = 2026, ClientId = active.Id,
            ArrivalDate = new DateOnly(2026, 7, 1), DepartureDate = new DateOnly(2026, 7, 3),
            Status = "Confirmed"
        });
        await StorePrivacyEventAsync(store, "evt_active", "external.inbound", "client", active.Id, new { guestName = "Luca Futuro" });

        var held = await PostAsync<PrivacyEraseResultDto>($"/api/privacy/subjects/client:{active.Id}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.Contains(held.Items, i => i.Collection == IntegrationEventService.EventsCollection && i.RecordId == "evt_active" && i.Action == PrivacyEraseAction.Retain);
        Assert.Equal("Luca Futuro", (await LoadPrivacyEventAsync(store, "evt_active")).Payload!["guestName"].GetString());
    }
}
