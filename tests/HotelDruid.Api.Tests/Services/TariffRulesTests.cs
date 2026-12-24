using HotelDruid.Api.Models;
using HotelDruid.Api.Services;

namespace HotelDruid.Api.Tests.Services;

public class TariffRulesTests
{
    [Fact]
    public void ExistingTariff_WithoutRateUnit_IsDaily()
    {
        Assert.Equal(TariffRules.Daily, TariffRules.NormalizeRateUnit(null));
        Assert.Equal(TariffRules.Daily, TariffRules.NormalizeRateUnit(""));
        Assert.Equal(TariffRules.Daily, TariffRules.NormalizeRateUnit("Daily"));
    }

    [Fact]
    public void ArrivalDays_EmptyMask_MatchesAnyDay()
    {
        var tariff = DailyTariff();
        Assert.True(TariffRules.TryMatchStay(tariff, new DateOnly(2030, 5, 1), new DateOnly(2030, 5, 4), 1, out _, out _));
    }

    [Fact]
    public void ArrivalDays_SetMask_MatchesOnlyThoseWeekdays()
    {
        var tariff = DailyTariff();
        tariff.ArrivalDaysMask = 2; // Tuesday
        var tuesday = new DateOnly(2030, 5, 7);
        Assert.Equal(DayOfWeek.Tuesday, tuesday.DayOfWeek);
        Assert.True(TariffRules.TryMatchStay(tariff, tuesday, tuesday.AddDays(3), 1, out _, out _));
        Assert.False(TariffRules.TryMatchStay(tariff, tuesday.AddDays(1), tuesday.AddDays(4), 1, out _, out _));
    }

    [Fact]
    public void MinAndMaxNights_LimitTheStay()
    {
        var tariff = DailyTariff();
        tariff.MinNights = 3;
        tariff.MaxNights = 5;
        var arrival = new DateOnly(2030, 6, 1);
        Assert.False(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(2), 1, out _, out _));
        Assert.True(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(3), 1, out _, out _));
        Assert.True(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(5), 1, out _, out _));
        Assert.False(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(6), 1, out _, out _));
    }

    [Fact]
    public void Weekly_MatchesOnlyWholeWeeks()
    {
        var tariff = DailyTariff();
        tariff.RateUnit = TariffRules.Weekly;
        var arrival = new DateOnly(2030, 6, 1);
        Assert.True(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(7), 1, out var nights, out var units));
        Assert.Equal(7, nights);
        Assert.Equal(1, units);
        Assert.True(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(14), 1, out _, out units));
        Assert.Equal(2, units);
        Assert.False(TariffRules.TryMatchStay(tariff, arrival, arrival.AddDays(8), 1, out _, out _));
    }

    [Fact]
    public void Monthly_MatchesWholeCalendarMonths_IncludingMonthEndArrival()
    {
        var tariff = DailyTariff();
        tariff.RateUnit = TariffRules.Monthly;
        var arrival = new DateOnly(2031, 1, 31);
        Assert.True(TariffRules.TryGetWholeCalendarMonths(arrival, new DateOnly(2031, 2, 28), out var months));
        Assert.Equal(1, months);
        Assert.True(TariffRules.TryMatchStay(tariff, arrival, new DateOnly(2031, 2, 28), 1, out _, out var units));
        Assert.Equal(1, units);
        Assert.True(TariffRules.TryMatchStay(tariff, arrival, new DateOnly(2031, 3, 31), 1, out _, out units));
        Assert.Equal(2, units);
        Assert.False(TariffRules.TryMatchStay(tariff, arrival, new DateOnly(2031, 3, 1), 1, out _, out _));
    }

    [Fact]
    public void Priority_BeatsSpecificity()
    {
        var anyDay = DailyTariff();
        anyDay.Priority = 10;
        var exactTuesday = DailyTariff();
        exactTuesday.Priority = 1;
        exactTuesday.ArrivalDaysMask = 2;
        exactTuesday.MinNights = 3;
        exactTuesday.MaxNights = 3;

        Assert.True(TariffRules.IsBetterCandidate(anyDay, "any", exactTuesday, "tue"));
        Assert.False(TariffRules.IsBetterCandidate(exactTuesday, "tue", anyDay, "any"));
    }

    [Fact]
    public void EqualPriority_PrefersExactLength_ThenArrivalDays_ThenGuestMinimum()
    {
        var anyDay = DailyTariff();
        var minStay = DailyTariff();
        minStay.MinNights = 3;
        var exact = DailyTariff();
        exact.MinNights = 3;
        exact.MaxNights = 3;
        var tuesday = DailyTariff();
        tuesday.ArrivalDaysMask = 2;
        var guests = DailyTariff();
        guests.MinGuestCount = 2;

        Assert.True(TariffRules.Specificity(exact).CompareTo(TariffRules.Specificity(minStay)) > 0);
        Assert.True(TariffRules.Specificity(minStay).CompareTo(TariffRules.Specificity(anyDay)) > 0);
        Assert.True(TariffRules.Specificity(tuesday).CompareTo(TariffRules.Specificity(anyDay)) > 0);
        Assert.True(TariffRules.Specificity(guests).CompareTo(TariffRules.Specificity(anyDay)) > 0);
    }

    [Fact]
    public void PricePerPerson_StaysPerNight_ForWeeklyAndMonthly()
    {
        var weekly = TariffRules.ComputeTotal(700, units: 2, nights: 14, guestCount: 3, pricePerPerson: 10);
        Assert.Equal(1400 + (14 * 2 * 10), weekly);

        var monthly = TariffRules.ComputeTotal(2000, units: 1, nights: 28, guestCount: 2, pricePerPerson: 15);
        Assert.Equal(2000 + (28 * 1 * 15), monthly);
    }

    private static TariffStorageModel DailyTariff() => new()
    {
        Name = "Rack",
        PricePerNight = 100,
        IsActive = true,
        RateUnit = TariffRules.Daily
    };
}
