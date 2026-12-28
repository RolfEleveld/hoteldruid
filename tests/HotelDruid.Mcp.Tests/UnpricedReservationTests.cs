using System.Net.Http.Json;
using HotelDruid.Mcp;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Mcp.Tests;

[Collection("mcp")]
public sealed class UnpricedReservationTests(HotelFixture hotel)
{
    [Fact]
    public async Task Create_reservation_says_when_the_stay_has_no_price()
    {
        var created = await hotel.Http.PostAsJsonAsync("/api/rooms", new { Name = "919", Capacity = 2, HasBeds = "S" });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());

        var reserved = await new ReservationTools(hotel.Client).Create(
            "Unpriced",
            "Eva",
            room: "919",
            arrival: "2027-04-10",
            departure: "2027-04-12",
            guests: 1,
            source: "desk");

        Assert.True(reserved.Ok, reserved.Summary);
        Assert.Contains("no price", reserved.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not a finished reservation", reserved.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.True(reserved.Data!["unpriced"]!.GetValue<bool>());
        Assert.Contains("not finished", reserved.Next, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Create_reservation_keeps_the_plain_reserved_line_when_a_tariff_matches()
    {
        var roomResponse = await hotel.Http.PostAsJsonAsync("/api/rooms", new { Name = "920", Capacity = 2, HasBeds = "S" });
        var roomBody = await roomResponse.Content.ReadAsStringAsync();
        Assert.True(roomResponse.IsSuccessStatusCode, roomBody);
        using var roomDoc = System.Text.Json.JsonDocument.Parse(roomBody);
        var roomId = roomDoc.RootElement.TryGetProperty("id", out var camel)
            ? camel.GetString()
            : roomDoc.RootElement.GetProperty("Id").GetString();

        var tariffResponse = await hotel.Http.PostAsJsonAsync("/api/tariffs", new
        {
            name = "Rack 920",
            applicabilityMode = "AnyDay",
            pricePerNight = 90,
            priority = 1,
            isActive = true,
            targetType = "Room",
            rateUnit = "Daily"
        });
        var tariffBody = await tariffResponse.Content.ReadAsStringAsync();
        Assert.True(tariffResponse.IsSuccessStatusCode, tariffBody);
        using var tariffDoc = System.Text.Json.JsonDocument.Parse(tariffBody);
        var tariffId = tariffDoc.RootElement.TryGetProperty("id", out var tariffCamel)
            ? tariffCamel.GetString()
            : tariffDoc.RootElement.GetProperty("Id").GetString();

        var assigned = await hotel.Http.PostAsJsonAsync("/api/tariff-assignments", new
        {
            tariffId,
            targetType = "Room",
            targetId = roomId
        });
        Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync());

        var reserved = await new ReservationTools(hotel.Client).Create(
            "Priced",
            "Luca",
            room: "920",
            arrival: "2027-04-10",
            departure: "2027-04-12",
            guests: 1,
            source: "desk");

        Assert.True(reserved.Ok, reserved.Summary);
        Assert.StartsWith("Reserved 920", reserved.Summary);
        Assert.DoesNotContain("no price", reserved.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(reserved.Data!["unpriced"]!.GetValue<bool>());
    }
}
