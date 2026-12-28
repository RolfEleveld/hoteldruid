using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

public class TariffContributionMathTests
{
    private static readonly TaxPolicy InclusiveSeven = new(true, 7m, 7m, 19m, 19m, "PersonNight", 2m);
    private static readonly TaxPolicy ExclusiveTen = new(false, 10m, 10m, 20m, 20m, "RoomNight", 3m);

    private static TariffCostProfileStorageModel Profile() => new()
    {
        VariableCostPerRoomNight = 20m,
        VariableCostPerGuestNight = 5m,
        VariableCostPerStay = 10m,
        RoomGroupFixedCosts = 1000m,
        PropertyFixedCostShare = 500m,
        TargetOccupancyPercent = 50m
    };

    [Fact]
    public void Inclusive_vat_is_removed_and_city_tax_stays_out_of_net_revenue()
    {
        var quoted = 107m;
        var (_, net, vat) = StayTax.Split(quoted, 7m, inclusive: true);
        Assert.Equal(100m, net);
        Assert.Equal(7m, vat);

        var result = TariffContributionMath.Compute(new TariffContributionInputs(
            quoted, 1, 1, InclusiveSeven, Profile(), null, new TariffChannelCommissionStorageModel { ChannelKey = "Direct" },
            null, null, AvailableRoomNights: 100, AllocatedFixedCosts: 1500m));

        Assert.Equal(100m, result.NetRevenue);
        Assert.Equal(2m, result.CityTaxExcluded);
        Assert.Equal(StayTax.CityTax(1, 1, "PersonNight", 2m), result.CityTaxExcluded);
    }

    [Fact]
    public void Exclusive_vat_keeps_quoted_amount_as_net()
    {
        var result = TariffContributionMath.Compute(new TariffContributionInputs(
            100m, 1, 1, ExclusiveTen, Profile(), null, null, null, null, 100, 1500m));
        Assert.Equal(100m, result.NetRevenue);
        Assert.Equal(110m, result.GuestPaid);
        Assert.Equal(3m, result.CityTaxExcluded);
    }

    [Fact]
    public void DbI_subtracts_variable_costs_and_channel_commission()
    {
        var channel = new TariffChannelCommissionStorageModel
        {
            ChannelKey = "Booking.com",
            GrossCommissionPercent = 15m,
            FixedFeePerStay = 2m
        };
        var result = TariffContributionMath.Compute(new TariffContributionInputs(
            200m, 2, 2, new TaxPolicy(false, null, null, null, null, "None", 0m),
            Profile(),
            new TariffCostOverrideStorageModel { ExtraVariableCostPerNight = 4m, IncludedBreakfastPerGuestNight = 3m },
            channel, null, null, 200, 0m));

        var variable = TariffContributionMath.VariableCosts(Profile(), new TariffCostOverrideStorageModel { ExtraVariableCostPerNight = 4m, IncludedBreakfastPerGuestNight = 3m }, 2, 2);
        var commission = StayTax.Round(200m * 0.15m + 2m);
        Assert.Equal(StayTax.Round(200m - variable - commission), result.DbIPerStay);
    }

    [Fact]
    public void Booker_discount_and_commission_follow_booker_cycle()
    {
        var result = TariffContributionMath.Compute(new TariffContributionInputs(
            100m, 1, 1, new TaxPolicy(false, null, null, null, null, "None", 0m),
            Profile(), null, null, 10m, 5m, 100, 0m));
        var afterDiscount = 95m;
        var commission = 9.5m;
        var variable = TariffContributionMath.VariableCosts(Profile(), null, 1, 1);
        Assert.Equal(afterDiscount, result.NetRevenue);
        Assert.Equal(commission, result.Commission);
        Assert.Equal(StayTax.Round(afterDiscount - variable - commission), result.DbIPerStay);
    }

    [Fact]
    public void DbII_allocates_fixed_costs_over_available_nights_times_target_occupancy()
    {
        var result = TariffContributionMath.Compute(new TariffContributionInputs(
            200m, 2, 1, new TaxPolicy(false, null, null, null, null, "None", 0m),
            Profile(), null, null, null, null, AvailableRoomNights: 100, AllocatedFixedCosts: 1500m));
        var expectedFixed = StayTax.Round(2 * (1500m / (100m * 0.50m)));
        Assert.Equal(expectedFixed, result.AllocatedFixedCosts);
        Assert.Equal(StayTax.Round(result.DbIPerStay - expectedFixed), result.DbIIPerStay);
    }

    [Fact]
    public void Advisory_is_grey_without_profile_red_when_dbi_negative_amber_when_dbii_negative_green_otherwise()
    {
        Assert.Equal("Grey", TariffContributionMath.Advisory(false, 10, 10));
        Assert.Equal("Red", TariffContributionMath.Advisory(true, -1, -5));
        Assert.Equal("Amber", TariffContributionMath.Advisory(true, 4, -1));
        Assert.Equal("Green", TariffContributionMath.Advisory(true, 4, 1));

        var grey = TariffContributionMath.Compute(new TariffContributionInputs(
            100m, 1, 1, ExclusiveTen, null, null, null, null, null, 10, 0));
        Assert.Equal("Grey", grey.Advisory);
    }

    [Fact]
    public void Floor_and_break_even_rates_drive_db_to_zero()
    {
        var input = new TariffContributionInputs(
            180m, 1, 1, new TaxPolicy(false, null, null, null, null, "None", 0m),
            Profile(), null, null, null, null, 100, 1500m);
        var live = TariffContributionMath.Compute(input);
        var floor = TariffContributionMath.Compute(input with { QuotedRate = live.FloorRate });
        var brk = TariffContributionMath.Compute(input with { QuotedRate = live.BreakEvenRate });
        Assert.True(floor.DbIPerStay >= -0.05m);
        Assert.True(brk.DbIIPerStay >= -0.05m);
        Assert.True(live.BreakEvenRate >= live.FloorRate);
        Assert.NotNull(live.BreakEvenOccupancyPercent);
    }

    [Fact]
    public void Leap_day_roll_forward_lands_on_february_28_in_a_non_leap_year()
    {
        var shifted = TariffContributionMath.ShiftDate(new DateOnly(2024, 2, 29), 1, 0);
        Assert.Equal(new DateOnly(2025, 2, 28), shifted);
        Assert.True(TariffContributionMath.SeasonsOverlap(new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 20)));
        Assert.False(TariffContributionMath.SeasonsOverlap(new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 11), new DateOnly(2026, 6, 20)));
    }

    [Fact]
    public void Annual_growth_percent_compares_current_with_prior_year()
    {
        Assert.Equal(25m, TariffContributionMath.GrowthPercent(125m, 100m));
        Assert.Equal(0m, TariffContributionMath.GrowthPercent(0m, 0m));
        Assert.Null(TariffContributionMath.GrowthPercent(50m, 0m));
    }
}
