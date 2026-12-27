namespace HotelDruid.Channels;

/// <summary>
/// Daily offer prices for channel quotes. A night uses the tariff price after
/// the first season that covers that night. Extra guests pay PricePerPerson
/// per night. Departure morning is not a charged night.
/// </summary>
public static class ChannelDailyRates
{
    public static double ApplySeason(double unitPrice, ChannelTariffSeason season)
    {
        if (string.Equals(season.AdjustmentType, "FixedOverride", StringComparison.OrdinalIgnoreCase))
            return season.Value;
        if (string.Equals(season.AdjustmentType, "AmountAdjustment", StringComparison.OrdinalIgnoreCase))
            return unitPrice + season.Value;
        return unitPrice * (1 + season.Value / 100.0);
    }

    public static double NightPrice(ChannelTariffInfo tariff, IReadOnlyList<ChannelTariffSeason> seasons, DateOnly night)
    {
        var price = tariff.PricePerNight;
        foreach (var season in seasons)
        {
            if (!string.Equals(season.TariffId, tariff.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (night < season.StartDate || night > season.EndDate)
                continue;
            return ApplySeason(price, season);
        }

        return price;
    }

    public static double StayTotal(IReadOnlyList<ChannelNightRate> nights, int guests, double? pricePerPerson)
    {
        var extraGuests = Math.Max(0, Math.Max(1, guests) - 1);
        var perPerson = pricePerPerson ?? 0;
        var total = 0d;
        foreach (var night in nights)
            total += night.Price + extraGuests * perPerson;
        return total;
    }
}
