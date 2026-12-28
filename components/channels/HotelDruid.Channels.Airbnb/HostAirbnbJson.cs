using System.Text.Json;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Airbnb calendar JSON. Only offers the hotel enabled on the Airbnb channel
/// set are published. A rate-plan map with rows keeps only those mapped offers.
/// </summary>
public static class HostAirbnbJson
{
    public static HostAirbnbCalendar Build(
        HostAirbnbTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates)
    {
        var calendar = new HostAirbnbCalendar
        {
            ListingId = string.IsNullOrWhiteSpace(target.ListingId) ? target.HotelId : target.ListingId,
            ChannelId = target.ChannelId
        };
        var currency = string.IsNullOrWhiteSpace(target.CurrencyCode) ? rates.Currency : target.CurrencyCode;
        var prices = rates.OfferRates.ToDictionary(row => row.OfferId, StringComparer.OrdinalIgnoreCase);

        foreach (var set in availability.Snapshot.Sets)
        {
            foreach (var offer in set.Offers)
            {
                if (!HostChannelOffers.AllowsOffer(offer.OfferId, rates, availability, target.RatePlanMap))
                    continue;
                if (!HostChannelOffers.AllowsRoomType(offer.RoomTypeId, rates))
                    continue;
                prices.TryGetValue(offer.OfferId, out var rate);
                var listing = HostChannelOffers.Map(target.RoomTypeMap, offer.RoomTypeId);
                if (string.IsNullOrWhiteSpace(listing) || string.Equals(listing, offer.RoomTypeId, StringComparison.OrdinalIgnoreCase))
                    listing = calendar.ListingId;
                var ratePlan = HostChannelOffers.Map(target.RatePlanMap, offer.OfferId);
                foreach (var night in offer.Nights)
                {
                    var price = rate?.Nights.FirstOrDefault(row => string.Equals(row.Date, night.Date, StringComparison.Ordinal))?.Price
                        ?? rate?.PricePerNight
                        ?? 0;
                    calendar.Days.Add(new HostAirbnbCalendarDay
                    {
                        Date = night.Date,
                        ListingId = listing,
                        RatePlanId = ratePlan,
                        OfferId = offer.OfferId,
                        Available = !set.Closed && night.Published > 0,
                        Inventory = set.Closed ? 0 : Math.Max(0, night.Published),
                        Price = price,
                        Currency = string.IsNullOrWhiteSpace(currency) ? "EUR" : currency
                    });
                }
            }
        }

        calendar.Days = calendar.Days
            .OrderBy(row => row.Date, StringComparer.Ordinal)
            .ThenBy(row => row.OfferId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return calendar;
    }

    public static string Serialize(HostAirbnbCalendar calendar)
        => JsonSerializer.Serialize(calendar, ChannelHostJson.Options);

    public static string PayloadHash(HostAirbnbCalendar calendar)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Serialize(calendar)))).ToLowerInvariant();

    public static IReadOnlyList<HostAirbnbReservation> ParseReservations(string json, HostAirbnbTarget target)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var rows = new List<HostAirbnbReservation>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
                Add(rows, item, target);
            return rows;
        }

        if (root.TryGetProperty("reservations", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
                Add(rows, item, target);
        }
        else
        {
            Add(rows, root, target);
        }

        return rows;
    }

    private static void Add(List<HostAirbnbReservation> rows, JsonElement item, HostAirbnbTarget target)
    {
        var reference = Text(item, "confirmation_code") ?? Text(item, "confirmationCode") ?? Text(item, "id");
        if (string.IsNullOrWhiteSpace(reference))
            return;
        var status = Text(item, "status") ?? Text(item, "status_type") ?? "";
        var listing = Text(item, "listing_id") ?? Text(item, "listingId");
        var roomType = Reverse(target.RoomTypeMap, listing);
        rows.Add(new HostAirbnbReservation
        {
            BookingReference = reference.Trim(),
            Event = EventOf(status),
            Arrival = Date(Text(item, "start_date") ?? Text(item, "startDate")),
            Departure = Date(Text(item, "end_date") ?? Text(item, "endDate")),
            Guests = Number(item, "guest_count") ?? Number(item, "number_of_guests") ?? 1,
            RoomTypeId = string.IsNullOrWhiteSpace(roomType) ? null : roomType,
            OfferId = Reverse(target.RatePlanMap, Text(item, "rate_plan_id") ?? Text(item, "ratePlanId")),
            GuestName = Text(item, "guest_last_name") ?? Text(item, "guestLastName") ?? Text(item, "last_name"),
            FirstName = Text(item, "guest_first_name") ?? Text(item, "guestFirstName") ?? Text(item, "first_name"),
            GuestEmail = Text(item, "guest_email") ?? Text(item, "guestEmail"),
            GuestPhone = Text(item, "guest_phone") ?? Text(item, "guestPhone"),
            Notes = Text(item, "notes"),
            RequestType = "reservation"
        });
    }

    private static string EventOf(string status)
    {
        var value = status.Trim().ToLowerInvariant();
        if (value.Contains("cancel", StringComparison.Ordinal))
            return HostAirbnbEvents.Cancelled;
        if (value.Contains("alter", StringComparison.Ordinal) || value.Contains("modif", StringComparison.Ordinal))
            return HostAirbnbEvents.Modified;
        return HostAirbnbEvents.New;
    }

    private static string Reverse(Dictionary<string, string>? map, string? partnerId)
    {
        if (string.IsNullOrWhiteSpace(partnerId))
            return "";
        if (map is null || map.Count == 0)
            return partnerId;
        foreach (var pair in map)
        {
            if (string.Equals(pair.Value, partnerId, StringComparison.OrdinalIgnoreCase))
                return pair.Key;
        }
        return partnerId;
    }

    private static string Date(string? value)
        => DateOnly.TryParse(value, out var day) ? day.ToString("yyyy-MM-dd") : value ?? "";

    private static string? Text(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        if (item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString();
        foreach (var property in item.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }
        return null;
    }

    private static int? Number(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        if (item.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) && number > 0)
            return number;
        foreach (var property in item.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.TryGetInt32(out number) && number > 0)
                return number;
        }
        return null;
    }
}
