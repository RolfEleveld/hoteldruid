using System.Text.Json;

namespace HotelDruid.Api.Services;

internal enum EventReferenceKind { Any, Guest, Transaction }

internal static class IntegrationEventReferences
{
    private static readonly HashSet<string> GuestEntities = Set(
        "client", "clients", "guest", "guests", "guestsubject", "booker", "bookers", "customer",
        "payer", "payers", "debtor", "debtors", "principal", "accessprincipal", "person");

    private static readonly HashSet<string> GuestFields = Set(
        "clientid", "clientids", "guestid", "guestids", "bookerid", "bookerids", "customerid", "customerids",
        "payerid", "payerids", "debtorid", "debtorids", "subjectid", "subjectids", "principalid",
        "primaryguestid", "leadguestid", "recipientid", "companionids", "personid");

    private static readonly HashSet<string> TransactionFields = Set(
        "booking", "bookings", "bookingid", "bookingids", "cancelledbookingid", "cancelledbookingids",
        "originalbookingid", "newbookingid", "previousbookingid", "oldbookingid", "reservationid", "reservationids",
        "sale", "sales", "saleid", "saleids", "posid", "possaleid", "possaleids", "possales",
        "documentid", "documentids", "invoiceid", "invoiceids", "billingdocumentid", "creditnoteid",
        "journalid", "journalids", "paymentid", "paymentids", "transactionid", "transactionids",
        "ledgerentryid", "ledgerentryids", "folioid", "folioids", "chargeid", "chargesids",
        "openitemid", "bookingguestid", "bookingguestids", "bookingcostid", "commissionid",
        "dunningdocumentid", "sourceid", "sourceids", "entityid", "entityids", "referenceid",
        "recordid", "recordids", "parentid", "relatedid", "relatedids", "id", "ids");

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    internal static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return new string(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    internal static bool IsId(string key)
    {
        var n = Normalize(key);
        return n is "id" or "ids" || n.EndsWith("id", StringComparison.Ordinal) || n.EndsWith("ids", StringComparison.Ordinal)
               || n is "subject" ;
    }

    internal static EventReferenceKind EntityKind(string? type)
    {
        var n = Normalize(type);
        if (GuestEntities.Contains(n)) return EventReferenceKind.Guest;
        return string.IsNullOrEmpty(n) ? EventReferenceKind.Any : EventReferenceKind.Transaction;
    }

    internal static IEnumerable<(string Value, EventReferenceKind Kind)> Extract(IntegrationEventStorage ev)
    {
        var result = new List<(string, EventReferenceKind)>();
        var entityKind = Normalize(ev.EntityType);
        if (!string.IsNullOrWhiteSpace(ev.EntityId) && entityKind is not ("maintenancerun" or "room" or "rooms"))
            result.Add((ev.EntityId, EntityKind(ev.EntityType)));

        if (ev.Payload is not null)
        {
            foreach (var (key, value) in ev.Payload)
                Walk(key, value, EventReferenceKind.Any, result, IsReferenceField(key));
        }
        return result;
    }

    internal static bool IsGuestField(string key) => GuestFields.Contains(Normalize(key));

    internal static bool IsReferenceField(string key)
    {
        var n = Normalize(key);
        if (GuestFields.Contains(n) || TransactionFields.Contains(n)) return true;
        if (n.Contains("room", StringComparison.Ordinal) || n.Contains("maintenance", StringComparison.Ordinal) || n == "runid")
            return false;
        return n.EndsWith("id", StringComparison.Ordinal) || n.EndsWith("ids", StringComparison.Ordinal);
    }

    private static void Walk(string key, JsonElement value, EventReferenceKind parent, List<(string, EventReferenceKind)> result, bool capture)
    {
        var n = Normalize(key);
        var kind = parent;
        if (GuestFields.Contains(n) || GuestEntities.Contains(n)) kind = EventReferenceKind.Guest;
        else if (n is "booking" or "bookings" or "sale" or "sales" or "invoice" or "document" or "payment"
                 || (TransactionFields.Contains(n) && n is not ("id" or "ids" or "entityid" or "entityids" or "sourceid" or "sourceids")))
            kind = EventReferenceKind.Transaction;

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                if (capture && value.GetString() is { Length: > 0 } s)
                    result.Add((s, kind));
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    Walk(key, item, parent, result, capture);
                break;
            case JsonValueKind.Object:
                foreach (var prop in value.EnumerateObject())
                {
                    var childCapture = IsReferenceField(prop.Name);
                    Walk(prop.Name, prop.Value, kind, result, childCapture);
                }
                break;
        }
    }

    internal static async Task<Dictionary<string, T>> ReadAsync<T>(IKeyValueStore store, string collection) where T : class
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        var index = await store.GetIndexAsync(collection);
        foreach (var id in index.Values.Distinct(StringComparer.Ordinal))
        {
            var item = await store.GetAsync<T>(collection, id);
            if (item is not null) result[id] = item;
        }
        return result;
    }

    internal static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
