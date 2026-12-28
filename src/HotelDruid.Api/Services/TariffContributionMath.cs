using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed record TariffContributionInputs(
    decimal QuotedRate,
    int Nights,
    int GuestCount,
    TaxPolicy Tax,
    TariffCostProfileStorageModel? Profile,
    TariffCostOverrideStorageModel? Override,
    TariffChannelCommissionStorageModel? Channel,
    decimal? BookerCommissionPercent,
    decimal? BookerDiscountPercent,
    int AvailableRoomNights,
    decimal AllocatedFixedCosts);

public static class TariffContributionMath
{
    public const string Grey = "Grey";
    public const string Red = "Red";
    public const string Amber = "Amber";
    public const string Green = "Green";

    public static DateOnly ShiftDate(DateOnly date, int years, int dayOffset)
    {
        var shifted = years == 0 ? date : date.AddYears(years);
        return dayOffset == 0 ? shifted : shifted.AddDays(dayOffset);
    }

    public static bool SeasonsOverlap(DateOnly startA, DateOnly endA, DateOnly startB, DateOnly endB)
        => startA <= endB && startB <= endA;

    public static decimal ApplyRateAdjustment(decimal rate, decimal? percent, decimal? amount)
    {
        var next = rate;
        if (percent is not null)
            next *= 1m + percent.Value / 100m;
        if (amount is not null)
            next += amount.Value;
        return StayTax.Round(Math.Max(0m, next));
    }

    public static string Advisory(bool hasProfile, decimal dbI, decimal dbII)
    {
        if (!hasProfile)
            return Grey;
        if (dbI < 0)
            return Red;
        if (dbII < 0)
            return Amber;
        return Green;
    }

    public static TariffContributionBreakdownDto Compute(TariffContributionInputs input)
    {
        var nights = Math.Max(1, input.Nights);
        var guests = Math.Max(1, input.GuestCount);
        var quotedStay = StayTax.Round(Math.Max(0m, input.QuotedRate));
        var (guestPaid, net, vat) = StayTax.Split(quotedStay, input.Tax.Stay, input.Tax.Inclusive);
        var cityTax = StayTax.CityTax(nights, guests, input.Tax.CityBasis, input.Tax.CityAmount);

        var variable = VariableCosts(input.Profile, input.Override, nights, guests);
        var netAfterDiscount = net;
        decimal commission;
        if (input.BookerCommissionPercent is not null || input.BookerDiscountPercent is not null)
        {
            var discountPct = ClampPercent(input.BookerDiscountPercent ?? 0m);
            var commissionPct = ClampPercent(input.BookerCommissionPercent ?? 0m);
            var discount = StayTax.Round(net * discountPct / 100m);
            netAfterDiscount = net - discount;
            commission = StayTax.Round(netAfterDiscount * commissionPct / 100m);
        }
        else
        {
            var channel = input.Channel;
            var grossPct = ClampPercent(channel?.GrossCommissionPercent ?? 0m);
            var netPct = ClampPercent(channel?.NetCommissionPercent ?? 0m);
            var fee = channel?.FixedFeePerStay ?? 0m;
            commission = StayTax.Round(guestPaid * grossPct / 100m + net * netPct / 100m + fee);
        }

        var dbIStay = StayTax.Round(netAfterDiscount - variable - commission);
        var target = TargetOccupancy(input.Profile);
        var allocated = input.AllocatedFixedCosts;
        var denom = input.AvailableRoomNights * target;
        var fixedPerNight = denom <= 0 ? 0m : allocated / denom;
        var allocatedForStay = StayTax.Round(fixedPerNight * nights);
        var dbIIStay = StayTax.Round(dbIStay - allocatedForStay);
        var margin = netAfterDiscount == 0 ? 0m : StayTax.Round(dbIStay / netAfterDiscount * 100m);

        var floor = SolveRate(input, nights, guests, extraFixed: 0m);
        var breakEven = SolveRate(input, nights, guests, extraFixed: allocatedForStay);
        decimal? breakEvenOcc = null;
        if (dbIStay > 0 && input.AvailableRoomNights > 0 && allocated > 0)
        {
            var occ = nights * allocated / (input.AvailableRoomNights * dbIStay) * 100m;
            breakEvenOcc = StayTax.Round(occ);
        }
        else if (allocated <= 0 && input.Profile is not null)
        {
            breakEvenOcc = 0m;
        }

        var advisory = Advisory(input.Profile is not null, dbIStay, dbIIStay);
        return new TariffContributionBreakdownDto(
            quotedStay,
            guestPaid,
            vat,
            netAfterDiscount,
            cityTax,
            variable,
            commission,
            allocatedForStay,
            StayTax.Round(dbIStay / nights),
            StayTax.Round(dbIIStay / nights),
            dbIStay,
            dbIIStay,
            margin,
            floor,
            breakEven,
            breakEvenOcc,
            advisory,
            null,
            input.Channel?.ChannelKey,
            []);
    }

    public static decimal VariableCosts(
        TariffCostProfileStorageModel? profile,
        TariffCostOverrideStorageModel? ov,
        int nights,
        int guests)
    {
        var roomNight = profile?.VariableCostPerRoomNight ?? 0m;
        var guestNight = profile?.VariableCostPerGuestNight ?? 0m;
        var perStay = profile?.VariableCostPerStay ?? 0m;
        var breakfast = ov?.IncludedBreakfastPerGuestNight ?? 0m;
        var meals = ov?.IncludedMealsPerGuestNight ?? 0m;
        var extraNight = ov?.ExtraVariableCostPerNight ?? 0m;
        var extraStay = ov?.ExtraVariableCostPerStay ?? 0m;
        return StayTax.Round(
            roomNight * nights
            + guestNight * nights * guests
            + perStay
            + breakfast * nights * guests
            + meals * nights * guests
            + extraNight * nights
            + extraStay);
    }

    public static decimal TargetOccupancy(TariffCostProfileStorageModel? profile)
    {
        var pct = profile?.TargetOccupancyPercent ?? 0m;
        if (pct < 1m) pct = 1m;
        if (pct > 100m) pct = 100m;
        return pct / 100m;
    }

    public static decimal AllocatedFixed(TariffCostProfileStorageModel? profile)
        => (profile?.RoomGroupFixedCosts ?? 0m) + (profile?.PropertyFixedCostShare ?? 0m);

    public static decimal? GrowthPercent(decimal current, decimal prior)
    {
        if (prior == 0m)
            return current == 0m ? 0m : null;
        return StayTax.Round((current - prior) / Math.Abs(prior) * 100m);
    }

    private static decimal ClampPercent(decimal value)
    {
        if (value < 0m) return 0m;
        if (value > 100m) return 100m;
        return value;
    }

    private static decimal SolveRate(TariffContributionInputs input, int nights, int guests, decimal extraFixed)
    {
        var variable = VariableCosts(input.Profile, input.Override, nights, guests);
        var neededNet = variable + extraFixed;
        var vat = input.Tax.Stay ?? 0m;
        var inclusive = input.Tax.Inclusive && vat > 0m;

        decimal NetFromQuoted(decimal quoted)
        {
            var (_, net, _) = StayTax.Split(quoted, input.Tax.Stay, input.Tax.Inclusive);
            return net;
        }

        decimal DbI(decimal quoted)
        {
            var clone = input with { QuotedRate = quoted };
            return ComputeWithoutSolve(clone, nights, guests).DbI;
        }

        // Binary search the quoted stay rate that drives DB I (or DB II when extraFixed is applied) to zero.
        decimal lo = 0m, hi = Math.Max(neededNet * 4m + 100m, 100m);
        for (var i = 0; i < 24 && DbI(hi) - extraFixed < 0; i++)
            hi *= 2m;

        for (var i = 0; i < 40; i++)
        {
            var mid = (lo + hi) / 2m;
            var db = DbI(mid) - extraFixed;
            if (db >= 0m)
                hi = mid;
            else
                lo = mid;
        }

        var stayRate = StayTax.Round(hi);
        _ = NetFromQuoted(stayRate);
        _ = inclusive;
        return nights <= 1 ? stayRate : StayTax.Round(stayRate / nights);
    }

    private static (decimal DbI, decimal Net) ComputeWithoutSolve(TariffContributionInputs input, int nights, int guests)
    {
        var quotedStay = StayTax.Round(Math.Max(0m, input.QuotedRate));
        var (guestPaid, net, _) = StayTax.Split(quotedStay, input.Tax.Stay, input.Tax.Inclusive);
        var variable = VariableCosts(input.Profile, input.Override, nights, guests);
        var netAfterDiscount = net;
        decimal commission;
        if (input.BookerCommissionPercent is not null || input.BookerDiscountPercent is not null)
        {
            var discountPct = ClampPercent(input.BookerDiscountPercent ?? 0m);
            var commissionPct = ClampPercent(input.BookerCommissionPercent ?? 0m);
            var discount = StayTax.Round(net * discountPct / 100m);
            netAfterDiscount = net - discount;
            commission = StayTax.Round(netAfterDiscount * commissionPct / 100m);
        }
        else
        {
            var channel = input.Channel;
            var grossPct = ClampPercent(channel?.GrossCommissionPercent ?? 0m);
            var netPct = ClampPercent(channel?.NetCommissionPercent ?? 0m);
            var fee = channel?.FixedFeePerStay ?? 0m;
            commission = StayTax.Round(guestPaid * grossPct / 100m + net * netPct / 100m + fee);
        }

        return (StayTax.Round(netAfterDiscount - variable - commission), netAfterDiscount);
    }
}
