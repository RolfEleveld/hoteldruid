using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// Stay matching, priority, and unit pricing for room tariffs.
/// Daily prices are per night. Weekly prices are per whole week of 7 nights.
/// Monthly prices are per whole calendar month. PricePerPerson stays per night.
/// </summary>
public static class TariffRules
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

    /// <summary>
    /// Arrival days: ArrivalDaysMask when stored, otherwise the older WeekdaysMask.
    /// 0 or empty means any day.
    /// </summary>
    public static int ArrivalMask(TariffStorageModel tariff)
    {
        if (tariff.ArrivalDaysMask.HasValue)
            return tariff.ArrivalDaysMask.Value;
        return tariff.WeekdaysMask ?? 0;
    }

    public static int WeekdayBit(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => 1,
        DayOfWeek.Tuesday => 2,
        DayOfWeek.Wednesday => 4,
        DayOfWeek.Thursday => 8,
        DayOfWeek.Friday => 16,
        DayOfWeek.Saturday => 32,
        DayOfWeek.Sunday => 64,
        _ => 0
    };

    public static bool TryMatchStay(
        TariffStorageModel tariff,
        DateOnly arrivalDate,
        DateOnly departureDate,
        int guestCount,
        out int nights,
        out int units)
    {
        nights = 0;
        units = 0;
        if (departureDate <= arrivalDate)
            return false;

        nights = departureDate.DayNumber - arrivalDate.DayNumber;
        var guests = Math.Max(1, guestCount);
        var mask = ArrivalMask(tariff);
        if (mask != 0 && (mask & WeekdayBit(arrivalDate)) == 0)
            return false;

        if (tariff.MinNights is int minNights && minNights > 0 && nights < minNights)
            return false;
        if (tariff.MaxNights is int maxNights && maxNights > 0 && nights > maxNights)
            return false;
        if (tariff.MinGuestCount is int minGuests && minGuests > 0 && guests < minGuests)
            return false;

        var rateUnit = NormalizeRateUnit(tariff.RateUnit);
        if (rateUnit == Weekly)
        {
            if (nights % 7 != 0)
                return false;
            units = nights / 7;
            return units > 0;
        }

        if (rateUnit == Monthly)
            return TryGetWholeCalendarMonths(arrivalDate, departureDate, out units);

        units = nights;
        return true;
    }

    /// <summary>
    /// True when departure is arrival plus a whole number of calendar months.
    /// If the arrival day does not exist in a later month, the month ends on the last day of that month.
    /// </summary>
    public static bool TryGetWholeCalendarMonths(DateOnly arrivalDate, DateOnly departureDate, out int months)
    {
        months = 0;
        if (departureDate <= arrivalDate)
            return false;

        for (var candidate = 1; candidate <= 240; candidate++)
        {
            var end = arrivalDate.AddMonths(candidate);
            if (end == departureDate)
            {
                months = candidate;
                return true;
            }

            if (end > departureDate)
                return false;
        }

        return false;
    }

    public static TariffSpecificity Specificity(TariffStorageModel tariff)
    {
        var min = tariff.MinNights is int minNights && minNights > 0 ? minNights : (int?)null;
        var max = tariff.MaxNights is int maxNights && maxNights > 0 ? maxNights : (int?)null;
        var exactLength = min.HasValue && max.HasValue && min.Value == max.Value ? 1 : 0;
        var rateUnit = NormalizeRateUnit(tariff.RateUnit);
        var lengthRule = exactLength == 1 || min.HasValue || max.HasValue || rateUnit != Daily ? 1 : 0;
        var arrivalDays = ArrivalMask(tariff) != 0 ? 1 : 0;
        var guestMin = tariff.MinGuestCount is int guests && guests > 0 ? 1 : 0;
        return new TariffSpecificity(exactLength, lengthRule, arrivalDays, guestMin);
    }

    /// <summary>
    /// Highest Priority wins. Equal priority uses the more specific rule, then tariff id order.
    /// </summary>
    public static bool IsBetterCandidate(
        TariffStorageModel candidate,
        string candidateId,
        TariffStorageModel? best,
        string? bestId)
    {
        if (best is null || bestId is null)
            return true;
        if (candidate.Priority != best.Priority)
            return candidate.Priority > best.Priority;

        var spec = Specificity(candidate).CompareTo(Specificity(best));
        if (spec != 0)
            return spec > 0;

        return string.Compare(candidateId, bestId, StringComparison.OrdinalIgnoreCase) < 0;
    }

    public static double ApplySeason(double unitPrice, TariffSeasonStorageModel season) => season.AdjustmentType switch
    {
        "FixedOverride" => season.Value,
        "AmountAdjustment" => unitPrice + season.Value,
        _ => unitPrice * (1 + season.Value / 100.0)
    };

    public static double ComputeTotal(double adjustedUnitPrice, int units, int nights, int guestCount, double? pricePerPerson)
    {
        var extraGuests = Math.Max(0, Math.Max(1, guestCount) - 1);
        var perPersonPerNight = pricePerPerson ?? 0;
        return (units * adjustedUnitPrice) + (nights * extraGuests * perPersonPerNight);
    }
}

public readonly record struct TariffSpecificity(int ExactLength, int LengthRule, int ArrivalDays, int GuestMin)
    : IComparable<TariffSpecificity>
{
    public int CompareTo(TariffSpecificity other)
    {
        var compared = ExactLength.CompareTo(other.ExactLength);
        if (compared != 0) return compared;
        compared = LengthRule.CompareTo(other.LengthRule);
        if (compared != 0) return compared;
        compared = ArrivalDays.CompareTo(other.ArrivalDays);
        if (compared != 0) return compared;
        return GuestMin.CompareTo(other.GuestMin);
    }
}
