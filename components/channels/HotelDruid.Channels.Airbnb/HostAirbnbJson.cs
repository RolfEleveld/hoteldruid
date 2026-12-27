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
}
