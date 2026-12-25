namespace HotelDruid.Channels;

/// <summary>
/// Offers sold to channels use Daily tariffs only. An empty rate unit is Daily.
/// </summary>
public static class ChannelOfferRules
{
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";
    public const string Monthly = "Monthly";

    public static string NormalizeRateUnit(string? rateUnit)
    {
        if (string.Equals(rateUnit, Weekly, StringComparison.OrdinalIgnoreCase))
            return Weekly;
        if (string.Equals(rateUnit, Monthly, StringComparison.OrdinalIgnoreCase))
            return Monthly;
        return Daily;
    }

    public static bool IsDaily(string? rateUnit)
        => NormalizeRateUnit(rateUnit) == Daily;
}
