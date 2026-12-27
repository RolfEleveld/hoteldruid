using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public sealed class HostQuoteQuery
{
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public int Guests { get; set; } = 1;
    public string? RoomTypeId { get; set; }
    public string? OfferId { get; set; }
    public string? TariffId { get; set; }
    public string? Lang { get; set; }
}

public sealed class HostQuoteNight
{
    public string Date { get; set; } = "";
    public double Price { get; set; }
    public int Published { get; set; }
}

public sealed class HostQuoteOffer
{
    public string OfferId { get; set; } = "";
    public string OfferName { get; set; } = "";
    public string RoomTypeId { get; set; } = "";
    public string? RoomTypeName { get; set; }
    public string TariffId { get; set; } = "";
    public int? MaxGuests { get; set; }
    public int Published { get; set; }
    public List<HostQuoteNight> Nights { get; set; } = [];
    public double Total { get; set; }
    public string Currency { get; set; } = "EUR";
}

public sealed class HostQuoteResult
{
    public string ChannelId { get; set; } = "";
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public int Guests { get; set; }
    public int Nights { get; set; }
    public string Currency { get; set; } = "EUR";
    public string RequestType { get; set; } = ChannelLimits.KindReservation;
    public bool HotelOnline { get; set; }
    public bool NeedsApproval { get; set; } = true;
    public List<HostQuoteOffer> Quotes { get; set; } = [];
}

/// <summary>
/// Stay quotes from cached availability and daily offer rates. A missing or
/// expired snapshot is refused. Availability is never invented.
/// </summary>
public static class HostQuote
{
    public static (HostQuoteResult? Result, string? Error) Build(
        string channelId,
        HostQuoteQuery query,
        HostCachedAvailability? availability,
        HostCachedRates? rates,
        bool hotelOnline,
        DateTimeOffset now)
    {
        if (!ChannelReservationRules.TryStay(query.Arrival, query.Departure, out var arrival, out var departure, out var dateError))
            return (null, dateError);

        var guests = query.Guests < 1 ? 1 : query.Guests;
        if (availability is null)
            return (null, "availability-missing");
        if (availability.ExpiresAtUtc <= now)
            return (null, "availability-expired");
        if (rates is null)
            return (null, "rates-missing");
        if (rates.ExpiresAtUtc <= now)
            return (null, "rates-expired");
        if (rates.OfferRates.Count == 0)
            return (null, "rates-missing");

        var stayNights = ChannelAvailability.Nights(arrival, departure).ToList();
        if (stayNights.Count == 0)
            return (null, "dates-invalid");

        var result = new HostQuoteResult
        {
            ChannelId = channelId,
            Arrival = arrival.ToString("yyyy-MM-dd"),
            Departure = departure.ToString("yyyy-MM-dd"),
            Guests = guests,
            Nights = stayNights.Count,
            Currency = string.IsNullOrWhiteSpace(rates.Currency) ? "EUR" : rates.Currency,
            NeedsApproval = rates.NeedsApproval,
            RequestType = rates.NeedsApproval ? ChannelLimits.KindReservation : ChannelLimits.KindBooking,
            HotelOnline = hotelOnline
        };

        var types = rates.RoomTypes.ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var set in availability.Snapshot.Sets)
        {
            if (set.Closed)
                continue;
            foreach (var offer in set.Offers)
            {
                if (!Matches(offer, query))
                    continue;
                if (!HostChannelOffers.AllowsOffer(offer.OfferId, rates, availability, ratePlanMap: null))
                    continue;
                if (!HostChannelOffers.AllowsRoomType(offer.RoomTypeId, rates))
                    continue;
                var rate = rates.OfferRates.FirstOrDefault(row =>
                    string.Equals(row.OfferId, offer.OfferId, StringComparison.OrdinalIgnoreCase));
                if (rate is null)
                    continue;
                if (!string.IsNullOrWhiteSpace(query.TariffId)
                    && !string.Equals(rate.TariffId, query.TariffId, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(offer.TariffId, query.TariffId, StringComparison.OrdinalIgnoreCase))
                    continue;

                types.TryGetValue(offer.RoomTypeId, out var roomType);
                if (roomType?.MaxGuests is > 0 && guests > roomType.MaxGuests)
                    continue;

                var quoted = QuoteOffer(offer, rate, roomType, stayNights, guests, result.Currency);
                if (quoted is not null)
                    result.Quotes.Add(quoted);
            }
        }

        return (result, null);
    }

    public static HostQuoteOffer? Find(HostQuoteResult result, string? offerId, string? roomTypeId, string? tariffId)
    {
        foreach (var quote in result.Quotes)
        {
            if (!string.IsNullOrWhiteSpace(offerId)
                && !string.Equals(quote.OfferId, offerId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(roomTypeId)
                && !string.Equals(quote.RoomTypeId, roomTypeId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(tariffId)
                && !string.Equals(quote.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))
                continue;
            return quote;
        }

        return result.Quotes.Count == 1 && string.IsNullOrWhiteSpace(offerId) ? result.Quotes[0] : null;
    }

    private static bool Matches(ChannelOfferAvailability offer, HostQuoteQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.OfferId)
            && !string.Equals(offer.OfferId, query.OfferId, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(query.RoomTypeId)
            && !string.Equals(offer.RoomTypeId, query.RoomTypeId, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static HostQuoteOffer? QuoteOffer(
        ChannelOfferAvailability offer,
        ChannelOfferRate rate,
        ChannelRoomType? roomType,
        IReadOnlyList<DateOnly> stayNights,
        int guests,
        string currency)
    {
        var availability = offer.Nights
            .Where(night => DateOnly.TryParse(night.Date, out _))
            .ToDictionary(night => night.Date, StringComparer.Ordinal);
        var prices = rate.Nights
            .Where(night => DateOnly.TryParse(night.Date, out _))
            .ToDictionary(night => night.Date, StringComparer.Ordinal);

        var quoted = new HostQuoteOffer
        {
            OfferId = offer.OfferId,
            OfferName = string.IsNullOrWhiteSpace(offer.OfferName) ? rate.OfferName : offer.OfferName,
            RoomTypeId = offer.RoomTypeId,
            RoomTypeName = roomType?.Name,
            TariffId = string.IsNullOrWhiteSpace(offer.TariffId) ? rate.TariffId : offer.TariffId,
            MaxGuests = roomType?.MaxGuests,
            Currency = currency
        };

        var published = int.MaxValue;
        foreach (var night in stayNights)
        {
            var key = night.ToString("yyyy-MM-dd");
            if (!availability.TryGetValue(key, out var nightAvailability) || nightAvailability.Published <= 0)
                return null;
            if (!prices.TryGetValue(key, out var nightRate))
                return null;
            quoted.Nights.Add(new HostQuoteNight
            {
                Date = key,
                Price = nightRate.Price,
                Published = nightAvailability.Published
            });
            if (nightAvailability.Published < published)
                published = nightAvailability.Published;
        }

        quoted.Published = published == int.MaxValue ? 0 : published;
        quoted.Total = ChannelDailyRates.StayTotal(quoted.Nights.Select(night => new ChannelNightRate
        {
            Date = night.Date,
            Price = night.Price
        }).ToList(), guests, rate.PricePerPerson);
        return quoted;
    }
}
