using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Services;

public class BookerCycleTests
{
    private static readonly DateOnly From = new(2026, 11, 1);
    private static readonly DateOnly To = new(2026, 11, 30);

    [Fact]
    public void A_private_guest_is_the_booker_and_one_stay_stays_off_the_cycle()
    {
        Assert.Equal("klara", BookerCycle.Person(null, "klara"));
        Assert.Equal("agency", BookerCycle.Person("agency", "klara"));

        var rows = BookerCycle.Close(
            [Stay(null, "klara", new DateOnly(2026, 11, 12), 180)],
            Terms(),
            From,
            To);

        Assert.Empty(rows);
    }

    [Fact]
    public void Two_stays_by_the_same_guest_show_the_contribution_without_a_commission()
    {
        var rows = BookerCycle.Close(
            [
                Stay(null, "klara", new DateOnly(2026, 11, 4), 80),
                Stay(null, "klara", new DateOnly(2026, 11, 20), 80)
            ],
            Terms(),
            From,
            To);

        var row = Assert.Single(rows);
        Assert.Equal("klara", row.BookerId);
        Assert.Equal(2, row.Stays);
        Assert.Equal(160m, row.RoomRevenue);
        Assert.Equal(0m, row.Discount);
        Assert.Equal(160m, row.Contribution);
        Assert.Equal(0m, row.Commission);
    }

    [Fact]
    public void An_agency_with_two_stays_keeps_a_commission_after_the_discount()
    {
        var rows = BookerCycle.Close(
            [
                Stay("booking", "klara", new DateOnly(2026, 11, 8), 200),
                Stay("booking", "eva", new DateOnly(2026, 11, 18), 100),
                Stay("booking", "eva", new DateOnly(2026, 12, 2), 900)
            ],
            new Dictionary<string, BookerTerms> { ["booking"] = new(15, 10) },
            From,
            To);

        var row = Assert.Single(rows);
        Assert.Equal(2, row.Stays);
        Assert.Equal(300m, row.RoomRevenue);
        Assert.Equal(30m, row.Discount);
        Assert.Equal(270m, row.Contribution);
        Assert.Equal(40.50m, row.Commission);
    }

    [Fact]
    public void A_cancelled_stay_and_a_single_company_booking_do_not_enter_the_cycle()
    {
        var rows = BookerCycle.Close(
            [
                Stay("agency", "klara", new DateOnly(2026, 11, 8), 400, "Cancelled"),
                Stay("agency", "klara", new DateOnly(2026, 11, 18), 400),
                Stay(null, "klara", new DateOnly(2026, 11, 9), 50, "NoShow")
            ],
            new Dictionary<string, BookerTerms> { ["agency"] = new(20, 0) },
            From,
            To);

        Assert.Empty(rows);
    }

    private static Dictionary<string, BookerTerms> Terms() => new();

    private static BookerStay Stay(string? booker, string guest, DateOnly departure, double room, string status = "CheckedOut")
        => new(booker, guest, departure, null, status, room);
}
