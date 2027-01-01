using System.Text.Json;
using System.Text.RegularExpressions;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed partial class PrivacyService
{
    private static readonly HashSet<string> PersonalEventFields = new(StringComparer.Ordinal)
    {
        "name", "firstname", "lastname", "fullname", "firstname", "displayname", "surname", "familyname", "givenname",
        "middlename", "nickname", "salutation", "title", "person", "contact", "contacts",
        "email", "emails", "emailaddress", "emailaddresses", "mail",
        "phone", "phones", "phone2", "phone3", "phonenumber", "telephonenumber", "telephone", "mobile", "fax",
        "address", "addresses", "street", "streetname", "streetaddress", "streetnumber", "postalcode", "postcode",
        "zip", "zipcode", "city", "region", "country", "nation", "nationality", "secondnationality",
        "dateofbirth", "birthdate", "birthday", "dob", "birthcity", "birthregion", "birthnation", "birthplace",
        "passport", "passportnumber", "documentnumber", "documentexpiry", "documenttype", "documentcity",
        "documentregion", "documentnation", "identitydocument", "identitynumber", "idnumber",
        "taxid", "taxcode", "taxnumber", "vat", "vatnumber", "vatid", "codicefiscale", "fiscalcode", "nif", "pec",
        "sdicode", "iban", "bic", "cardnumber", "creditcard", "bankaccount",
        "gender", "sex", "licenseplate", "username",
        "note", "notes", "comment", "comments", "message", "messages", "remark", "remarks",
        "specialrequest", "specialrequests", "description", "reason", "cancellationreason",
        "reference", "references", "externalreference", "paymentreference", "prepaidreference",
        "preauthreference", "channelroomreference", "confirmationemail", "groupname"
    };

    private static readonly HashSet<string> PersonEventObjects = new(StringComparer.Ordinal)
    {
        "guest", "guests", "client", "clients", "customer", "customers", "booker", "bookers", "payer", "payers",
        "debtor", "debtors", "recipient", "invoicerecipient", "person", "people", "contact", "contacts",
        "companion", "companions", "principal", "user"
    };

    private static readonly HashSet<string> NonPersonEventObjects = new(StringComparer.Ordinal)
    {
        "room", "rooms", "tariff", "tariffs", "product", "products", "seller", "hotel", "item", "items"
    };

    private static readonly Regex GenericEmail = new(
        @"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ExistingAnonymousMarker = new(
        @"(Anonymous guest \(ANON-[A-F0-9]{8}\))",
        RegexOptions.CultureInvariant);

    private sealed class EventPrivacyPlan
    {
        public Dictionary<string, (IntegrationEventStorage Original, Dictionary<string, JsonElement>? Payload, bool Changed)> Events { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (EventDeliveryStorage Original, string? LastError, bool Changed)> Deliveries { get; } = new(StringComparer.Ordinal);
    }

    private sealed class EventScrubber
    {
        public required string Marker { get; init; }
        public required HashSet<string> Guests { get; init; }
        public required HashSet<string> Transactions { get; init; }
        public required HashSet<string> Emails { get; init; }
        public Regex? KnownText { get; init; }

        public bool Matches(IntegrationEventStorage ev)
        {
            foreach (var (value, kind) in IntegrationEventReferences.Extract(ev))
            {
                if (kind == EventReferenceKind.Guest)
                {
                    if (Guests.Contains(value)) return true;
                }
                else if (kind == EventReferenceKind.Transaction)
                {
                    if (Transactions.Contains(value)) return true;
                }
                else if (Guests.Contains(value) || Transactions.Contains(value)) return true;
            }
            return Emails.Count > 0 && ev.Payload is not null && ev.Payload.Values.Any(ContainsEmail);
        }

        private bool ContainsEmail(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => Emails.Contains(value.GetString()!.Trim()),
            JsonValueKind.Array => value.EnumerateArray().Any(ContainsEmail),
            JsonValueKind.Object => value.EnumerateObject().Any(p => ContainsEmail(p.Value)),
            _ => false
        };

        public string ReplaceKnownText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            // Split keeps existing markers at odd positions; never rewrite a marker.
            var parts = ExistingAnonymousMarker.Split(text);
            for (var i = 0; i < parts.Length; i++)
            {
                if (AnonymousGuest.IsMarker(parts[i])) continue;
                var part = parts[i];
                var emailParts = new List<string>();
                var last = 0;
                foreach (Match m in GenericEmail.Matches(part))
                {
                    emailParts.Add(ReplaceLiteral(part[last..m.Index]));
                    emailParts.Add(Marker);
                    last = m.Index + m.Length;
                }
                emailParts.Add(ReplaceLiteral(part[last..]));
                // Markers inserted by the email replacement must not be processed again.
                parts[i] = string.Concat(emailParts);
            }
            return string.Concat(parts);

            string ReplaceLiteral(string value) => KnownText is null ? value : KnownText.Replace(value, _ => Marker);
        }

        public Dictionary<string, JsonElement>? ScrubPayload(IntegrationEventStorage ev)
        {
            if (ev.Payload is null) return null;
            var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (key, value) in ev.Payload)
            {
                var outputKey = ReplaceKnownText(key);
                if (result.ContainsKey(outputKey)) outputKey = key;
                result[outputKey] = JsonSerializer.SerializeToElement(Scrub(key, value, "", ev.EventType, true, false, false));
            }
            return result;
        }

        private object? Scrub(string key, JsonElement value, string parent, string eventType, bool topLevel, bool force, bool otherGuest)
        {
            var n = IntegrationEventReferences.Normalize(key);
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;

            var invoiceIdentity = n is "documentnumber" or "documenttype";
            var personal = force || IsPersonalEventField(n, parent);
            if (invoiceIdentity && !force && IsBillingEvent(eventType) && !PersonEventObjects.Contains(parent))
                personal = false;
            if (otherGuest) personal = false;

            if (!personal && IntegrationEventReferences.IsId(key))
                return JsonValue(value);

            switch (value.ValueKind)
            {
                case JsonValueKind.String:
                {
                    var text = value.GetString() ?? "";
                    if (string.IsNullOrEmpty(text)) return text;
                    if (AnonymousGuest.IsMarker(text)) return text;
                    if (personal || (!otherGuest && PersonEventObjects.Contains(n))) return Marker;
                    if (otherGuest)
                        return KnownText is null ? text : ReplaceKnownInOtherGuest(text);
                    return ReplaceKnownText(text);
                }
                case JsonValueKind.Number:
                    return personal ? Marker : value.Clone();
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return value.Clone();
                case JsonValueKind.Array:
                    return value.EnumerateArray()
                        .Select(item => Scrub(key, item, parent, eventType, false, personal, otherGuest))
                        .ToList();
                case JsonValueKind.Object:
                {
                    var nestedOther = otherGuest || BelongsToOtherGuest(value);
                    var childForce = !nestedOther && (force || (personal && !PersonEventObjects.Contains(n)));
                    var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var prop in value.EnumerateObject())
                    {
                        var outputKey = nestedOther ? prop.Name : ReplaceKnownText(prop.Name);
                        if (result.ContainsKey(outputKey)) outputKey = prop.Name;
                        result[outputKey] = Scrub(prop.Name, prop.Value, n, eventType, false, childForce, nestedOther);
                    }
                    return result;
                }
                default:
                    return value.Clone();
            }
        }

        private string ReplaceKnownInOtherGuest(string text)
        {
            var parts = ExistingAnonymousMarker.Split(text);
            for (var i = 0; i < parts.Length; i++)
                if (!AnonymousGuest.IsMarker(parts[i]))
                    parts[i] = KnownText!.Replace(parts[i], _ => Marker);
            return string.Concat(parts);
        }

        private bool BelongsToOtherGuest(JsonElement obj)
        {
            var foundOther = false;
            foreach (var prop in obj.EnumerateObject())
            {
                var n = IntegrationEventReferences.Normalize(prop.Name);
                if (n is not ("clientid" or "guestid" or "subjectid" or "customerid" or "payerid")) continue;
                if (prop.Value.ValueKind != JsonValueKind.String) continue;
                var id = prop.Value.GetString();
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (Guests.Contains(id)) return false;
                foundOther = true;
            }
            return foundOther;
        }
    }

    private static bool IsBillingEvent(string eventType)
        => eventType.StartsWith("invoice.", StringComparison.OrdinalIgnoreCase)
           || eventType.Contains("fattura", StringComparison.OrdinalIgnoreCase)
           || eventType.StartsWith("billing.", StringComparison.OrdinalIgnoreCase);

    private static bool IsPersonalEventField(string n, string parent)
    {
        if (n is "name" or "title" or "description" && NonPersonEventObjects.Contains(parent))
            return false;
        if (PersonalEventFields.Contains(n)) return true;
        if (n.EndsWith("email", StringComparison.Ordinal) || n.EndsWith("emails", StringComparison.Ordinal)
            || n.EndsWith("emailaddress", StringComparison.Ordinal)
            || n.Contains("phone", StringComparison.Ordinal)
            || n.Contains("address", StringComparison.Ordinal)
            || n.Contains("passport", StringComparison.Ordinal)
            || n.EndsWith("firstname", StringComparison.Ordinal)
            || n.EndsWith("lastname", StringComparison.Ordinal)
            || n.EndsWith("fullname", StringComparison.Ordinal)
            || n.Contains("birth", StringComparison.Ordinal))
            return true;
        return n.EndsWith("name", StringComparison.Ordinal)
               && (PersonEventObjects.Contains(n[..^4]) || PersonEventObjects.Contains(parent));
    }

    private static object? JsonValue(JsonElement value) =>
        value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : value.Clone();

    private EventScrubber CreateEventScrubber(SubjectBundle bundle)
    {
        var guests = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { bundle.SubjectId };
        var transactions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var marker = MarkerFor(bundle);

        static void Add(HashSet<string> set, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) set.Add(value);
        }
        void AddKnown(string? value, int minLength = 3)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var v = value.Trim();
            if (v.Length >= minLength && !AnonymousGuest.IsMarker(v)) known.Add(v);
        }

        Add(guests, bundle.ClientId);
        if (bundle.Client is { } c)
        {
            AddKnown(c.FirstName);
            AddKnown(c.LastName);
            AddKnown($"{c.FirstName} {c.LastName}");
            AddKnown($"{c.LastName} {c.FirstName}");
            AddKnown(c.Nickname);
            foreach (var email in CollectEmails(c)) { Add(emails, email); AddKnown(email); }
            foreach (var phone in CollectPhones(c)) AddKnown(phone, 5);
            AddKnown(c.Street, 4);
            AddKnown(c.DocumentNumber, 4);
            AddKnown(c.TaxCode, 4);
            AddKnown(c.VatNumber, 4);
            AddKnown(c.Notes, 4);
            if (c.DateOfBirth.HasValue) AddKnown(c.DateOfBirth.Value.ToString("yyyy-MM-dd"));
        }

        foreach (var (id, booking) in bundle.Bookings)
        {
            Add(transactions, id);
            AddKnown(booking.Notes, 4);
            AddKnown(booking.ExternalReference, 4);
            AddKnown(booking.PrepaidReference, 4);
            AddKnown(booking.ChannelRoomReference, 4);
        }
        foreach (var (id, cancelled) in bundle.CancelledBookings)
        {
            Add(transactions, id);
            Add(transactions, cancelled.BookingId);
            AddKnown(cancelled.Notes, 4);
        }
        foreach (var (id, _) in bundle.BookingGuests) Add(transactions, id);
        foreach (var (id, _) in bundle.Folios) Add(transactions, id);

        var ownPayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, payer) in bundle.Payers)
        {
            var own = bundle.ClientId is not null
                ? string.IsNullOrWhiteSpace(payer.ClientId) || string.Equals(payer.ClientId, bundle.ClientId, StringComparison.OrdinalIgnoreCase)
                : string.Equals(bundle.SubjectId, "payer:" + id, StringComparison.OrdinalIgnoreCase);
            if (!own) continue;
            ownPayers.Add(id);
            Add(guests, id);
            Add(guests, "payer:" + id);
            AddKnown(payer.Name, 4);
            AddKnown(payer.Street, 4);
            AddKnown(payer.TaxId, 4);
            AddKnown(payer.VatNumber, 4);
            AddKnown(payer.CodiceFiscale, 4);
            AddKnown(payer.Pec);
            Add(emails, payer.Pec);
        }
        foreach (var (id, debtor) in bundle.Debtors)
        {
            if (debtor.PayerId is not null && ownPayers.Contains(debtor.PayerId))
            {
                Add(guests, id);
                AddKnown(debtor.Name, 4);
            }
        }
        foreach (var (id, principal) in bundle.Principals)
        {
            Add(guests, id);
            Add(guests, "principal:" + id);
            AddKnown(principal.Username, 4);
            AddKnown(principal.Email);
            Add(emails, principal.Email);
        }
        foreach (var (id, doc, _) in bundle.Documents) Add(transactions, id);
        foreach (var (id, payment) in bundle.PrepaymentPayments)
        {
            Add(transactions, id);
            AddKnown(payment.Reference, 4);
        }
        foreach (var (id, payment) in bundle.DebtorPayments)
        {
            Add(transactions, id);
            AddKnown(payment.Reference, 4);
        }
        foreach (var (id, _) in bundle.MoneyHistory) Add(transactions, id);
        foreach (var entry in bundle.LedgerEntries)
        {
            Add(transactions, entry.Id);
            Add(transactions, entry.JournalId);
            AddKnown(entry.PayerName, 4);
            AddKnown(entry.Reference, 4);
        }
        foreach (var (id, _) in bundle.DunningDocuments) Add(transactions, id);
        foreach (var (id, _) in bundle.Commissions) Add(transactions, id);
        foreach (var (id, _) in bundle.Messages) Add(transactions, id);

        // Never replace structural identifiers that happen to share text with a known personal value.
        if (bundle.SubjectKind != "Client" && bundle.SubjectKind != "Payer")
            AddKnown(bundle.DisplayName, 4);

        Regex? regex = null;
        if (known.Count > 0)
        {
            var alternatives = string.Join("|", known.OrderByDescending(v => v.Length).ThenBy(v => v, StringComparer.Ordinal).Select(Regex.Escape));
            regex = new Regex(@"(?<![\p{L}\p{N}])(?:" + alternatives + @")(?![\p{L}\p{N}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }

        return new EventScrubber
        {
            Marker = marker,
            Guests = guests,
            Transactions = transactions,
            Emails = emails,
            KnownText = regex
        };
    }

    private async Task<EventPrivacyPlan> BuildEventPrivacyPlanAsync(SubjectBundle bundle)
    {
        var plan = new EventPrivacyPlan();
        var events = await IntegrationEventReferences.ReadAsync<IntegrationEventStorage>(_store, IntegrationEventService.EventsCollection);
        if (events.Count == 0) return plan;

        var scrubber = CreateEventScrubber(bundle);
        foreach (var (id, ev) in events)
        {
            if (!scrubber.Matches(ev)) continue;
            var payload = scrubber.ScrubPayload(ev);
            var changed = JsonSerializer.Serialize(ev.Payload) != JsonSerializer.Serialize(payload);
            plan.Events[id] = (ev, payload, changed);
        }
        if (plan.Events.Count == 0) return plan;

        var deliveries = await IntegrationEventReferences.ReadAsync<EventDeliveryStorage>(_store, IntegrationEventService.DeliveriesCollection);
        foreach (var (id, delivery) in deliveries)
        {
            if (!plan.Events.ContainsKey(delivery.EventId) || string.IsNullOrEmpty(delivery.LastError)) continue;
            // A webhook may echo arbitrary personal data in its response. Keep only the anonymous marker.
            var changed = !AnonymousGuest.IsMarker(delivery.LastError);
            plan.Deliveries[id] = (delivery, changed ? scrubber.Marker : delivery.LastError, changed);
        }
        return plan;
    }

    private static List<PrivacyDataLocationDto> EventPrivacyLocations(EventPrivacyPlan plan, IReadOnlyList<PrivacyDataLocationDto> existing)
    {
        var retainedClient = existing.FirstOrDefault(l => l.Collection == "clients" && l.ProposedEraseAction == PrivacyEraseAction.Retain);
        var result = new List<PrivacyDataLocationDto>();
        foreach (var (id, item) in plan.Events)
        {
            result.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.IntegrationEvent,
                Collection: IntegrationEventService.EventsCollection,
                RecordId: id,
                Summary: $"Integration event {item.Original.EventType} ({id})",
                ReferenceDate: DateOnly.FromDateTime(IntegrationEventReferences.Utc(item.Original.OccurredAtUtc)),
                PersonalFields: item.Changed ? ["payload"] : [],
                HasLegalHold: retainedClient is not null,
                Holds: retainedClient?.Holds ?? [],
                ProposedEraseAction: retainedClient is not null ? PrivacyEraseAction.Retain
                    : item.Changed ? PrivacyEraseAction.Anonymize : PrivacyEraseAction.AlreadyErased));
        }
        foreach (var (id, item) in plan.Deliveries)
        {
            result.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.IntegrationEvent,
                Collection: IntegrationEventService.DeliveriesCollection,
                RecordId: id,
                Summary: $"Integration event delivery ({id})",
                ReferenceDate: DateOnly.FromDateTime(IntegrationEventReferences.Utc(item.Original.CreatedAtUtc)),
                PersonalFields: item.Changed ? ["lastError"] : [],
                HasLegalHold: retainedClient is not null,
                Holds: retainedClient?.Holds ?? [],
                ProposedEraseAction: retainedClient is not null ? PrivacyEraseAction.Retain
                    : item.Changed ? PrivacyEraseAction.Anonymize : PrivacyEraseAction.AlreadyErased));
        }
        return result;
    }

    private async Task ApplyEventPrivacyPlanAsync(SubjectBundle bundle, EventPrivacyPlan plan, IEnumerable<PrivacyDataLocationDto> locations)
    {
        var selected = locations
            .Where(l => l.ProposedEraseAction == PrivacyEraseAction.Anonymize)
            .Select(l => (l.Collection, l.RecordId))
            .ToHashSet();

        foreach (var (id, item) in plan.Deliveries)
        {
            if (!item.Changed || !selected.Contains((IntegrationEventService.DeliveriesCollection, id))) continue;
            var d = item.Original;
            await _store.UpdateAsync(IntegrationEventService.DeliveriesCollection, id, new EventDeliveryStorage
            {
                EventId = d.EventId, EventType = d.EventType, SubscriptionId = d.SubscriptionId,
                SubscriptionName = d.SubscriptionName, WebhookUrl = d.WebhookUrl, Format = d.Format,
                Status = d.Status, Attempts = d.Attempts, MaxAttempts = d.MaxAttempts,
                LastHttpStatus = d.LastHttpStatus, LastError = item.LastError,
                CreatedAtUtc = d.CreatedAtUtc, LastAttemptAtUtc = d.LastAttemptAtUtc, DeliveredAtUtc = d.DeliveredAtUtc
            });
        }

        foreach (var (id, item) in plan.Events)
        {
            if (!item.Changed || !selected.Contains((IntegrationEventService.EventsCollection, id))) continue;
            var e = item.Original;
            // Preserve the event id and its envelope; write directly without publishing another event.
            await _store.UpdateAsync(IntegrationEventService.EventsCollection, id, new IntegrationEventStorage
            {
                EventType = e.EventType, Source = e.Source, Direction = e.Direction,
                OccurredAtUtc = e.OccurredAtUtc, EntityType = e.EntityType, EntityId = e.EntityId,
                CorrelationId = e.CorrelationId, Actor = e.Actor, Payload = item.Payload
            });
        }
    }
}
