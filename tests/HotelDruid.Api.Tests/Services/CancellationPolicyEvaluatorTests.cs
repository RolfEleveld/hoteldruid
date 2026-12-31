using HotelDruid.Api.Services;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Services;

public sealed class CancellationPolicyEvaluatorTests
{
    private static readonly CancellationPolicyDto Policy = CancellationPolicyEvaluator.PropertyDefault();
    private static readonly DateOnly Arrival = new(2026, 7, 10);

    [Fact]
    public void Free_cancel_holds_until_seven_days_before_arrival_in_the_hotel_zone()
    {
        var utc = new DateTime(2026, 7, 2, 21, 0, 0, DateTimeKind.Utc); // 23:00 in Rome
        var preview = CancellationPolicyEvaluator.Evaluate(Policy, StayPolicyEvent.Cancel, Arrival, utc, "Europe/Rome", 200m, 2);
        Assert.Equal("FreeCancel", preview.Outcome);
        Assert.Equal(0, preview.PenaltyAmount);
    }

    [Fact]
    public void Day_boundary_uses_the_hotel_zone_not_utc()
    {
        var utc = new DateTime(2026, 7, 3, 22, 30, 0, DateTimeKind.Utc); // 00:30 on 4 July in Rome
        var preview = CancellationPolicyEvaluator.Evaluate(Policy, StayPolicyEvent.Cancel, Arrival, utc, "Europe/Rome", 200m, 2);
        Assert.NotEqual("FreeCancel", preview.Outcome);
        Assert.True(preview.PenaltyAmount > 0);
    }

    [Fact]
    public void Tier_charges_half_the_stay_inside_the_later_window()
    {
        var utc = new DateTime(2026, 7, 6, 10, 0, 0, DateTimeKind.Utc);
        var preview = CancellationPolicyEvaluator.Evaluate(Policy, StayPolicyEvent.Cancel, Arrival, utc, "UTC", 200m, 2);
        Assert.Equal(100m, preview.PenaltyAmount);
    }

    [Fact]
    public void Non_refundable_charges_the_full_stay()
    {
        var policy = Policy with { NonRefundable = true };
        var utc = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        var preview = CancellationPolicyEvaluator.Evaluate(policy, StayPolicyEvent.Cancel, Arrival, utc, "UTC", 200m, 2);
        Assert.Equal("NonRefundable", preview.Outcome);
        Assert.Equal(200m, preview.PenaltyAmount);
    }

    [Fact]
    public void No_show_defaults_to_the_full_stay()
    {
        var utc = new DateTime(2026, 7, 12, 8, 0, 0, DateTimeKind.Utc);
        var preview = CancellationPolicyEvaluator.Evaluate(Policy, StayPolicyEvent.NoShow, Arrival, utc, "UTC", 200m, 2);
        Assert.Equal("NoShow", preview.Outcome);
        Assert.Equal(200m, preview.PenaltyAmount);
    }

    [Fact]
    public void Next_day_arrival_is_late_arrival_not_a_no_show()
    {
        var utc = new DateTime(2026, 7, 11, 9, 0, 0, DateTimeKind.Utc);
        var noShow = CancellationPolicyEvaluator.Evaluate(Policy, StayPolicyEvent.NoShow, Arrival, utc, "UTC", 200m, 2);
        Assert.Equal("LateArrivalWindow", noShow.Outcome);
        Assert.True(noShow.LateArrivalEligible);

        var late = CancellationPolicyEvaluator.Evaluate(Policy, StayPolicyEvent.LateArrival, Arrival, utc, "UTC", 200m, 2);
        Assert.Equal("LateArrival", late.Outcome);
        Assert.Equal(100m, late.PenaltyAmount);
    }

    [Fact]
    public void Credit_note_scale_keeps_the_requested_gross()
    {
        var lines = new List<HotelDruid.Api.Models.BillingLineStorage>
        {
            new() { Description = "Room", Net = 90.91m, Tax = 9.09m, Gross = 100m, TaxCategory = "S", TaxRate = 10m }
        };
        var scaled = BillingService.ScaleLines(lines, 100m, 40m, "EUR");
        Assert.Equal(40m, scaled.Sum(line => line.Gross));
    }

    [Fact]
    public void Commission_prorates_with_the_remaining_base()
    {
        Assert.Equal(15m, ChannelCommissionService.Prorate(30m, 200m, 100m));
        Assert.Equal(0m, ChannelCommissionService.Prorate(30m, 200m, 0m));
    }
}
