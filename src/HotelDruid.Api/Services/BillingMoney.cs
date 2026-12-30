using System.Globalization;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Currency rounding for billing documents. Stay tax stays on two decimals; other currencies keep their ISO minor units.</summary>
public static class BillingMoney
{
    public static int Decimals(string? currency)
    {
        var code = (currency ?? "EUR").Trim().ToUpperInvariant();
        return code switch
        {
            "BIF" or "CLP" or "DJF" or "GNF" or "ISK" or "JPY" or "KMF" or "KRW" or "PYG" or "RWF" or "UGX" or "UYI" or "VND" or "VUV" or "XAF" or "XOF" or "XPF" => 0,
            "BHD" or "IQD" or "JOD" or "KWD" or "LYD" or "OMR" or "TND" => 3,
            _ => 2
        };
    }

    public static decimal Round(decimal value, string? currency)
        => decimal.Round(value, Decimals(currency), MidpointRounding.AwayFromZero);

    public static decimal Round(decimal value, int decimals)
        => decimal.Round(value, decimals, MidpointRounding.AwayFromZero);

    public static string Format(decimal value, string? currency)
        => Round(value, currency).ToString("F" + Decimals(currency), CultureInfo.InvariantCulture);

    public static decimal ToBase(decimal documentAmount, decimal exchangeRate, string? baseCurrency)
    {
        var rate = exchangeRate <= 0 ? 1 : exchangeRate;
        return Round(documentAmount * rate, baseCurrency);
    }

    public static (decimal Guest, decimal Net, decimal Tax) Split(decimal quoted, decimal? rate, bool inclusive, string? currency)
    {
        if (Decimals(currency) == 2)
            return StayTax.Split(quoted, rate, inclusive);

        var amount = Round(Math.Abs(quoted), currency);
        if (amount == 0 || rate is null or <= 0)
            return (amount, amount, 0m);

        if (inclusive)
        {
            var included = Round(amount * rate.Value / (100m + rate.Value), currency);
            if (included > amount)
                included = amount;
            return (amount, amount - included, included);
        }

        var added = Round(amount * rate.Value / 100m, currency);
        return (amount + added, amount, added);
    }
}
