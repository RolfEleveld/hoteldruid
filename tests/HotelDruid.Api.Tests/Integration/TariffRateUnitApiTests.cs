using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

/// <summary>
/// Slice 2: arrival days, min/max nights, priority, and Daily/Weekly/Monthly pricing.
/// </summary>
[Collection("Sequential")]
public class TariffRateUnitApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true
    };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    private record RoomDto(string? Id, string Name, int Capacity);
    private record TariffAssignmentDto(string? Id, string? TariffId, string TargetType, string? TargetId, DateTime? CreatedAt);
    private record TariffSeasonDto(string? Id, string? TariffId, string? Name, DateOnly StartDate, DateOnly EndDate, string AdjustmentType, double Value, DateTime? CreatedAt);
    private record ResolveDto(string TariffId, string TariffName, int Nights, double BasePricePerNight, double AdjustedPricePerNight, double TotalPrice, string? AppliedSeasonName, string ApplicabilityMode, string RateUnit = "Daily");
    private record BookingDto(string? Id, int Year, string? ClientId, string? RoomId, DateOnly? ArrivalDate, DateOnly? DepartureDate, string? Status, string? TariffId = null, double? TariffTotalPrice = null, int? ExpectedGuestCount = null);

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-tariff-rate-unit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, true); } catch { }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Resolve_MatchesArrivalDays()
    {
        var roomId = await CreateRoomAsync("RU-Arrival");
        var tuesdayId = await CreateTariffAsync(new
        {
            Name = "Tuesday",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 80.0,
            IsActive = true,
            ArrivalDaysMask = 2,
            RateUnit = "Daily"
        });
        await AssignAsync(tuesdayId, roomId);

        var tuesday = new DateOnly(2030, 5, 7);
        Assert.Equal(DayOfWeek.Tuesday, tuesday.DayOfWeek);
        var match = await ResolveAsync(roomId, tuesday, tuesday.AddDays(2));
        Assert.Equal(tuesdayId, match!.TariffId);

        var wednesday = await _client.GetAsync($"/api/tariffs/resolve?roomId={roomId}&arrivalDate={tuesday.AddDays(1):yyyy-MM-dd}&departureDate={tuesday.AddDays(3):yyyy-MM-dd}&guestCount=1");
        Assert.Equal(HttpStatusCode.NotFound, wednesday.StatusCode);
    }

    [Fact]
    public async Task Resolve_HonoursMinAndMaxNights()
    {
        var roomId = await CreateRoomAsync("RU-Nights");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Short stay",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 90.0,
            IsActive = true,
            MinNights = 2,
            MaxNights = 4,
            RateUnit = "Daily"
        });
        await AssignAsync(tariffId, roomId);

        var arrival = new DateOnly(2030, 6, 10);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(ResolveUrl(roomId, arrival, arrival.AddDays(1)))).StatusCode);
        Assert.Equal(tariffId, (await ResolveAsync(roomId, arrival, arrival.AddDays(2)))!.TariffId);
        Assert.Equal(tariffId, (await ResolveAsync(roomId, arrival, arrival.AddDays(4)))!.TariffId);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(ResolveUrl(roomId, arrival, arrival.AddDays(5)))).StatusCode);
    }

    [Fact]
    public async Task Resolve_PrefersHigherPriority_BeforeSpecificity()
    {
        var roomId = await CreateRoomAsync("RU-Priority");
        var rackId = await CreateTariffAsync(new
        {
            Name = "Rack",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 100.0,
            IsActive = true,
            Priority = 20,
            RateUnit = "Daily"
        });
        var specificId = await CreateTariffAsync(new
        {
            Name = "Tuesday three nights",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 70.0,
            IsActive = true,
            Priority = 1,
            ArrivalDaysMask = 2,
            MinNights = 3,
            MaxNights = 3,
            RateUnit = "Daily"
        });
        await AssignAsync(rackId, roomId);
        await AssignAsync(specificId, roomId);

        var tuesday = new DateOnly(2030, 5, 7);
        var result = await ResolveAsync(roomId, tuesday, tuesday.AddDays(3));
        Assert.Equal(rackId, result!.TariffId);
        Assert.Equal(300.0, result.TotalPrice);
    }

    [Fact]
    public async Task Resolve_Daily_PricesPerNight()
    {
        var roomId = await CreateRoomAsync("RU-Daily");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Daily rack",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 110.0,
            IsActive = true,
            RateUnit = "Daily"
        });
        await AssignAsync(tariffId, roomId);

        var arrival = new DateOnly(2030, 7, 1);
        var result = await ResolveAsync(roomId, arrival, arrival.AddDays(3), 1);
        Assert.Equal(tariffId, result!.TariffId);
        Assert.Equal("Daily", result.RateUnit);
        Assert.Equal(330.0, result.TotalPrice);
    }

    [Fact]
    public async Task Resolve_Weekly_PricesWholeWeeks()
    {
        var roomId = await CreateRoomAsync("RU-Weekly");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Week",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 700.0,
            IsActive = true,
            RateUnit = "Weekly"
        });
        await AssignAsync(tariffId, roomId);

        var arrival = new DateOnly(2030, 8, 2);
        var oneWeek = await ResolveAsync(roomId, arrival, arrival.AddDays(7));
        Assert.Equal(tariffId, oneWeek!.TariffId);
        Assert.Equal(700.0, oneWeek.TotalPrice);

        var twoWeeks = await ResolveAsync(roomId, arrival, arrival.AddDays(14));
        Assert.Equal(1400.0, twoWeeks!.TotalPrice);
    }

    [Fact]
    public async Task Resolve_Monthly_PricesWholeCalendarMonths_Including31January()
    {
        var roomId = await CreateRoomAsync("RU-Monthly");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Month",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 2000.0,
            IsActive = true,
            RateUnit = "Monthly"
        });
        await AssignAsync(tariffId, roomId);

        var january = await ResolveAsync(roomId, new DateOnly(2031, 1, 31), new DateOnly(2031, 2, 28));
        Assert.Equal(tariffId, january!.TariffId);
        Assert.Equal("Monthly", january.RateUnit);
        Assert.Equal(2000.0, january.TotalPrice);

        var twoMonths = await ResolveAsync(roomId, new DateOnly(2031, 1, 15), new DateOnly(2031, 3, 15));
        Assert.Equal(4000.0, twoMonths!.TotalPrice);
    }

    [Fact]
    public async Task Resolve_FallsThrough_WhenWeeklyOrMonthlyDurationDoesNotMatch()
    {
        var roomId = await CreateRoomAsync("RU-Fallthrough");
        var dailyId = await CreateTariffAsync(new
        {
            Name = "Daily",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 100.0,
            IsActive = true,
            Priority = 1,
            RateUnit = "Daily"
        });
        var weeklyId = await CreateTariffAsync(new
        {
            Name = "Weekly",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 500.0,
            IsActive = true,
            Priority = 10,
            RateUnit = "Weekly"
        });
        var monthlyId = await CreateTariffAsync(new
        {
            Name = "Monthly",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 1800.0,
            IsActive = true,
            Priority = 9,
            RateUnit = "Monthly"
        });
        await AssignAsync(dailyId, roomId);
        await AssignAsync(weeklyId, roomId);
        await AssignAsync(monthlyId, roomId);

        var arrival = new DateOnly(2030, 9, 1);
        var eightNights = await ResolveAsync(roomId, arrival, arrival.AddDays(8));
        Assert.Equal(dailyId, eightNights!.TariffId);
        Assert.Equal(800.0, eightNights.TotalPrice);

        var week = await ResolveAsync(roomId, arrival, arrival.AddDays(7));
        Assert.Equal(weeklyId, week!.TariffId);
        Assert.Equal(500.0, week.TotalPrice);
    }

    [Fact]
    public async Task Resolve_PricePerPerson_RemainsPerNight_ForWeeklyStay()
    {
        var roomId = await CreateRoomAsync("RU-Person");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Week plus guests",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 700.0,
            PricePerPerson = 20.0,
            IsActive = true,
            RateUnit = "Weekly"
        });
        await AssignAsync(tariffId, roomId);

        var arrival = new DateOnly(2030, 10, 4);
        var result = await ResolveAsync(roomId, arrival, arrival.AddDays(14), guestCount: 3);
        Assert.Equal(tariffId, result!.TariffId);
        Assert.Equal(1400.0 + (14 * 2 * 20.0), result.TotalPrice);
    }

    [Fact]
    public async Task Resolve_ExistingTariffWithoutRateUnit_BehavesAsDaily()
    {
        var roomId = await CreateRoomAsync("RU-Legacy");
        const string tariffId = "legacytariffdaily01";
        WriteLegacyTariff(tariffId, "Legacy rack", 95.0);
        await AssignAsync(tariffId, roomId);

        var arrival = new DateOnly(2030, 11, 3);
        var result = await ResolveAsync(roomId, arrival, arrival.AddDays(3));
        Assert.Equal(tariffId, result!.TariffId);
        Assert.Equal("Daily", result.RateUnit);
        Assert.Equal(285.0, result.TotalPrice);

        var stored = await _client.GetFromJsonAsync<JsonElement>($"/api/tariffs/{tariffId}", Json);
        Assert.Equal("Daily", stored.GetProperty("RateUnit").GetString());
    }

    [Fact]
    public async Task Resolve_SeasonAdjustsWeeklyUnitPrice()
    {
        var roomId = await CreateRoomAsync("RU-SeasonWeek");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Season week",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 700.0,
            IsActive = true,
            RateUnit = "Weekly"
        });
        await AssignAsync(tariffId, roomId);

        var season = await _client.PostAsJsonAsync("/api/tariff-seasons", new TariffSeasonDto(
            null, tariffId, "High", new DateOnly(2030, 7, 1), new DateOnly(2030, 8, 31), "PercentageAdjustment", 10.0, null));
        season.EnsureSuccessStatusCode();

        var arrival = new DateOnly(2030, 7, 6);
        var result = await ResolveAsync(roomId, arrival, arrival.AddDays(7));
        Assert.Equal(770.0, result!.AdjustedPricePerNight, 6);
        Assert.Equal(770.0, result.TotalPrice, 6);
    }

    [Fact]
    public async Task CreateBooking_UsesWeeklyTotal_OnTheSharedBookingPath()
    {
        var roomId = await CreateRoomAsync("RU-BookWeek");
        var tariffId = await CreateTariffAsync(new
        {
            Name = "Week book",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 650.0,
            IsActive = true,
            RateUnit = "Weekly"
        });
        await AssignAsync(tariffId, roomId);

        var arrival = new DateOnly(2031, 4, 5);
        var create = await _client.PostAsJsonAsync("/api/bookings", new BookingDto(
            null, 2031, "guest-week", roomId, arrival, arrival.AddDays(14), "Confirmed", ExpectedGuestCount: 1));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<BookingDto>(Json);
        Assert.Equal(tariffId, created!.TariffId);
        Assert.Equal(1300.0, created.TariffTotalPrice);
    }

    private async Task<string> CreateRoomAsync(string name)
    {
        var response = await _client.PostAsJsonAsync("/api/rooms", new RoomDto(null, name, 4));
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<RoomDto>(Json);
        return created!.Id!;
    }

    private async Task<string> CreateTariffAsync(object body)
    {
        var response = await _client.PostAsJsonAsync("/api/tariffs", body);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        return created.GetProperty("Id").GetString()!;
    }

    private async Task AssignAsync(string tariffId, string roomId)
    {
        var response = await _client.PostAsJsonAsync("/api/tariff-assignments", new TariffAssignmentDto(null, tariffId, "Room", roomId, null));
        response.EnsureSuccessStatusCode();
    }

    private async Task<ResolveDto?> ResolveAsync(string roomId, DateOnly arrival, DateOnly departure, int guestCount = 1)
    {
        var response = await _client.GetAsync(ResolveUrl(roomId, arrival, departure, guestCount));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<ResolveDto>(Json);
    }

    private static string ResolveUrl(string roomId, DateOnly arrival, DateOnly departure, int guestCount = 1)
        => $"/api/tariffs/resolve?roomId={roomId}&arrivalDate={arrival:yyyy-MM-dd}&departureDate={departure:yyyy-MM-dd}&guestCount={guestCount}";

    private void WriteLegacyTariff(string id, string name, double price)
    {
        var collection = Path.Combine(_root, "collections", "tariffs");
        var shard = StoreLayout.Shard(id);
        var folder = Path.Combine(collection, shard);
        Directory.CreateDirectory(folder);
        var json = $$"""
            {
              "name": "{{name}}",
              "applicabilityMode": "AnyDay",
              "pricePerNight": {{price.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
              "priority": 0,
              "isActive": true,
              "targetType": "Room"
            }
            """;
        File.WriteAllText(Path.Combine(folder, id + ".json"), json);
        File.WriteAllText(Path.Combine(collection, "_index.json"), $$"""
            {
              "{{id}}": "{{id}}"
            }
            """);
    }
}
