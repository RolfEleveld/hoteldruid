using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Api.Services.ExportImport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Tests.Integration.ExportImport;

[Collection("Sequential")]
public class ImportedBookingListPlacementTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly List<string> _roots = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        foreach (var root in _roots)
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch
            {
                // The test host can still hold files briefly.
            }
        }

        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(2026, 6, 15)]
    [InlineData(2026, 12, 31)]
    public async Task PhpImportedBookings_AppearOnTheMatchingDeskLists(int year, int month, int day)
    {
        var today = new DateOnly(year, month, day);
        var root = NewRoot();
        var stayArrival = today.AddDays(-2);
        var stayDeparture = today.AddDays(2);
        var arrivalDeparture = today.AddDays(2);
        var departureArrival = today.AddDays(-2);
        var reservationArrival = today.AddDays(10);
        var reservationDeparture = reservationArrival.AddDays(2);
        var noShowArrival = today.AddDays(-3);
        var noShowDeparture = today.AddDays(-1);
        var cancelledArrival = today.AddDays(8);
        var cancelledDeparture = today.AddDays(10);
        var otherYearArrival = new DateOnly(year - 1, 6, 10);
        var otherYearDeparture = new DateOnly(year - 1, 6, 12);

        using (var store = new FileKeyValueStore(root, NullLogger<FileKeyValueStore>.Instance))
        {
            var distributor = new ApiDistributor(
                store,
                new Mock<ISystemConfigurationStore>().Object,
                new CanonicalMapper(NullLogger<CanonicalMapper>.Instance),
                NullLogger<ApiDistributor>.Instance);

            var data = new Dictionary<string, CanonicalData>
            {
                ["guests"] = Table("guests",
                    Row(("id", 1L), ("last_name", "Rossi"), ("first_name", "Giulia")),
                    Row(("id", 2L), ("last_name", "Bianchi"), ("first_name", "Marco")),
                    Row(("id", 3L), ("last_name", "Verdi"), ("first_name", "Luca")),
                    Row(("id", 4L), ("last_name", "Neri"), ("first_name", "Sara")),
                    Row(("id", 5L), ("last_name", "Gialli"), ("first_name", "Paolo")),
                    Row(("id", 6L), ("last_name", "Blu"), ("first_name", "Elena"))),
                ["properties"] = Table("properties",
                    Row(("unit_id", "101"), ("max_occupancy", 2L)),
                    Row(("unit_id", "102"), ("max_occupancy", 2L)),
                    Row(("unit_id", "103"), ("max_occupancy", 2L)),
                    Row(("unit_id", "104"), ("max_occupancy", 2L)),
                    Row(("unit_id", "105"), ("max_occupancy", 2L)),
                    Row(("unit_id", "106"), ("max_occupancy", 2L))),
                [$"bookings{year - 1}"] = Table($"bookings{year - 1}",
                    PhpBooking(year - 1, 21, 6, "106", otherYearArrival, otherYearDeparture, guests: 2)),
                [$"cancelled_bookings{cancelledArrival.Year}"] = Table($"cancelled_bookings{cancelledArrival.Year}",
                    PhpBooking(cancelledArrival.Year, 16, 1, "101", cancelledArrival, cancelledDeparture, guests: 2))
            };

            var yearRows = new List<Dictionary<string, object?>>
            {
                PhpBooking(year, 11, 1, "101", stayArrival, stayDeparture, checkIn: stayArrival, guests: 2),
                PhpBooking(year, 12, 2, "102", today, arrivalDeparture, guests: 2),
                PhpBooking(year, 13, 3, "103", departureArrival, today, checkIn: departureArrival, guests: 2),
                PhpBooking(year, 15, 5, "105", noShowArrival, noShowDeparture, notes: "No show", guests: 1)
            };
            if (reservationArrival.Year == year)
                yearRows.Add(PhpBooking(year, 14, 4, "104", reservationArrival, reservationDeparture, guests: 2));
            else
                data[$"bookings{reservationArrival.Year}"] = Table($"bookings{reservationArrival.Year}",
                    PhpBooking(reservationArrival.Year, 14, 4, "104", reservationArrival, reservationDeparture, guests: 2));
            data[$"bookings{year}"] = Table($"bookings{year}", yearRows.ToArray());

            var result = await distributor.DistributeAsync(data);
            Assert.Empty(result.Errors);
        }

        await using var factory = CreateFactory(root, today);
        var client = factory.CreateClient();
        await UseUtcAsync(client);

        var yearBookings = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings?year={year}", Json);
        var otherYearBookings = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings?year={year - 1}", Json);
        Assert.NotNull(yearBookings);
        Assert.NotNull(otherYearBookings);
        Assert.DoesNotContain(yearBookings!, booking => booking.Year == year - 1);
        Assert.All(otherYearBookings!, booking => Assert.Equal(year - 1, booking.Year));
        Assert.Contains(otherYearBookings!, booking => booking.ArrivalDate == new DateOnly(year - 1, 6, 10));

        var ordered = yearBookings!
            .Where(booking => booking.ArrivalDate.HasValue)
            .OrderBy(booking => booking.ArrivalDate)
            .ThenBy(booking => booking.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.True(ordered.Count >= 4);
        Assert.True(ordered[0].ArrivalDate <= ordered[^1].ArrivalDate);

        var reservations = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings/reservations?year={reservationArrival.Year}", Json);
        var todayReservations = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings/reservations?year={year}", Json);
        var arrivals = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings/arrivals?year={year}&lookAheadDays=0", Json);
        var stays = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings/stays?year={year}", Json);
        var departures = await client.GetFromJsonAsync<List<BookingDto>>($"/api/bookings/departures?year={year}", Json);

        Assert.Contains(reservations!, booking => booking.ArrivalDate == reservationArrival);
        Assert.Contains(todayReservations!, booking => booking.ArrivalDate == today);
        Assert.DoesNotContain(reservations!, booking => booking.Status == "NoShow");
        Assert.DoesNotContain(todayReservations!, booking => booking.Status == "NoShow");
        Assert.DoesNotContain(reservations!, booking => booking.Status == "Cancelled");
        Assert.DoesNotContain(todayReservations!, booking => booking.Status == "Cancelled");
        Assert.Contains(yearBookings!, booking => booking.Status == "NoShow" && booking.ArrivalDate == noShowArrival);
        Assert.DoesNotContain(arrivals!, booking => booking.Status == "NoShow");
        Assert.DoesNotContain(stays!, booking => booking.Status == "NoShow");
        Assert.DoesNotContain(departures!, booking => booking.Status == "NoShow");

        Assert.Contains(arrivals!, booking => booking.ArrivalDate == today && booking.ActualArrivalDate is null);
        Assert.DoesNotContain(arrivals!, booking => booking.ArrivalDate == reservationArrival && reservationArrival != today);

        if (stayArrival <= today && today < stayDeparture)
            Assert.Contains(stays!, booking => booking.ActualArrivalDate == stayArrival && booking.DepartureDate == stayDeparture);
        Assert.DoesNotContain(stays!, booking => booking.DepartureDate == today);

        Assert.Contains(departures!, booking => booking.DepartureDate == today && booking.ActualArrivalDate == departureArrival);
        Assert.DoesNotContain(departures!, booking => booking.ActualDepartureDate.HasValue);

        var ranged = await client.GetFromJsonAsync<List<BookingDto>>(
            $"/api/bookings?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}",
            Json);
        Assert.Contains(ranged!, booking => booking.ArrivalDate == today);
        Assert.DoesNotContain(ranged!, booking => booking.ArrivalDate == reservationArrival);
        Assert.DoesNotContain(ranged!, booking => booking.Year == year - 1);
    }

    [Theory]
    [InlineData(2026, 6, 15)]
    [InlineData(2026, 12, 31)]
    public async Task HttpImportedBookings_KeepYearStatusAndDatePlacement(int year, int month, int day)
    {
        var today = new DateOnly(year, month, day);
        var sourceRoot = NewRoot();
        await using var sourceFactory = CreateFactory(sourceRoot, today);
        var source = sourceFactory.CreateClient();
        await UseUtcAsync(source);

        var roomResponse = await source.PostAsJsonAsync("/api/rooms", new { Name = "201", Capacity = 2, FloorNumber = "1" });
        roomResponse.EnsureSuccessStatusCode();
        var room = await roomResponse.Content.ReadFromJsonAsync<IdDto>(Json);
        var clientResponse = await source.PostAsJsonAsync("/api/clients", new { LastName = "Import", FirstName = "Guest" });
        clientResponse.EnsureSuccessStatusCode();
        var guest = await clientResponse.Content.ReadFromJsonAsync<IdDto>(Json);

        await CreateBooking(source, today.AddDays(12).Year, guest!.Id!, room!.Id!, today.AddDays(12), today.AddDays(14), "Confirmed");
        await CreateBooking(source, today.Year, guest.Id!, room.Id!, today, today.AddDays(2), "Confirmed");
        await CreateBooking(source, today.Year - 1, guest.Id!, room.Id!, new DateOnly(today.Year - 1, 3, 1), new DateOnly(today.Year - 1, 3, 4), "Confirmed");

        var created = await source.PostAsJsonAsync("/api/export/create", new { });
        created.EnsureSuccessStatusCode();
        var export = await created.Content.ReadFromJsonAsync<ExportCreated>(Json);
        Assert.NotNull(export);
        await WaitForExport(source, export!.ExportId);
        var zip = await source.GetByteArrayAsync($"/api/export/{export.ExportId}/download");

        var destinationRoot = NewRoot();
        await using var destinationFactory = CreateFactory(destinationRoot, today);
        var destination = destinationFactory.CreateClient();
        await UseUtcAsync(destination);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(zip), "file", "hotel.zip");
        var validated = await destination.PostAsync("/api/import/validate", form);
        validated.EnsureSuccessStatusCode();
        var validation = await validated.Content.ReadFromJsonAsync<ImportValidationDto>(Json);
        Assert.True(validation!.Valid, string.Join("; ", validation.Errors ?? []));

        var started = await destination.PostAsJsonAsync($"/api/import/{validation.PackageId}/execute", new { PackageId = validation.PackageId });
        started.EnsureSuccessStatusCode();
        var job = await started.Content.ReadFromJsonAsync<ImportExecuteDto>(Json);
        await WaitForImport(destination, job!.ImportId);

        var currentYear = await destination.GetFromJsonAsync<List<BookingDto>>($"/api/bookings?year={today.Year}", Json);
        var laterYear = await destination.GetFromJsonAsync<List<BookingDto>>($"/api/bookings?year={today.AddDays(12).Year}", Json);
        var previousYear = await destination.GetFromJsonAsync<List<BookingDto>>($"/api/bookings?year={today.Year - 1}", Json);
        Assert.Single(previousYear!);
        Assert.Contains(currentYear!, booking => booking.ArrivalDate == today);
        if (today.AddDays(12).Year == today.Year)
        {
            Assert.Equal(2, currentYear!.Count);
            Assert.Contains(currentYear, booking => booking.ArrivalDate == today.AddDays(12));
        }
        else
        {
            Assert.Single(currentYear!);
            Assert.Contains(laterYear!, booking => booking.ArrivalDate == today.AddDays(12));
        }

        var arrivals = await destination.GetFromJsonAsync<List<BookingDto>>("/api/bookings/arrivals?lookAheadDays=0", Json);
        var reservations = await destination.GetFromJsonAsync<List<BookingDto>>("/api/bookings/reservations", Json);
        Assert.Contains(arrivals!, booking => booking.ArrivalDate == today);
        Assert.Contains(reservations!, booking => booking.ArrivalDate == today.AddDays(12));
        Assert.DoesNotContain(arrivals!, booking => booking.ArrivalDate == today.AddDays(12));
    }

    private static WebApplicationFactory<Program> CreateFactory(string root, DateOnly today)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(new FixedBillingClock(today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)));
            });
        });

    private static async Task UseUtcAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/system/configuration");
        var config = response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<SystemConfiguration>(Json) ?? new SystemConfiguration()
            : new SystemConfiguration { DefaultCurrency = "EUR" };
        config.TimeZoneId = "UTC";
        var save = await client.PutAsJsonAsync("/api/system/configuration", config);
        save.EnsureSuccessStatusCode();
    }

    private string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "imported-booking-lists-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    private static async Task CreateBooking(HttpClient client, int year, string clientId, string roomId, DateOnly arrival, DateOnly departure, string status)
    {
        var response = await client.PostAsJsonAsync("/api/bookings", new
        {
            Year = year,
            ClientId = clientId,
            RoomId = roomId,
            Status = status,
            ArrivalDate = arrival.ToString("yyyy-MM-dd"),
            DepartureDate = departure.ToString("yyyy-MM-dd")
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task WaitForExport(HttpClient client, string exportId)
    {
        for (var i = 0; i < 40; i++)
        {
            var status = await client.GetFromJsonAsync<StatusDto>($"/api/export/{exportId}/status", Json);
            if (status?.Status is "completed" or "failed")
            {
                Assert.Equal("completed", status.Status);
                return;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("Export did not finish.");
    }

    private static async Task WaitForImport(HttpClient client, string importId)
    {
        for (var i = 0; i < 40; i++)
        {
            var status = await client.GetFromJsonAsync<StatusDto>($"/api/import/{importId}/status", Json);
            if (status?.Status is "completed" or "failed")
            {
                Assert.Equal("completed", status.Status);
                return;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("Import did not finish.");
    }

    private static Dictionary<string, object?> PhpBooking(
        int year,
        long bookingId,
        long guestId,
        string unitId,
        DateOnly arrival,
        DateOnly departure,
        DateOnly? checkIn = null,
        string? notes = null,
        long guests = 2)
    {
        var row = Row(
            ("booking_id", bookingId),
            ("guest_id", guestId),
            ("unit_id", unitId),
            ("start_date_id", DayIndex(year, arrival)),
            ("end_date_id", DayIndex(year, departure)),
            ("guest_count", guests),
            ("total_rate", 100d),
            ("conferma", "S"));
        if (checkIn.HasValue)
            row["checkin"] = checkIn.Value.ToString("yyyy-MM-dd") + " 15:00:00";
        if (!string.IsNullOrWhiteSpace(notes))
            row["commento"] = notes;
        return row;
    }

    private static int DayIndex(int year, DateOnly date)
        => date.DayNumber - new DateOnly(year, 1, 1).DayNumber + 1;

    private static CanonicalData Table(string name, params Dictionary<string, object?>[] rows)
        => new(name, rows.Length, rows.ToList(), new List<ColumnDefinition>());

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells)
        => cells.ToDictionary(cell => cell.Key, cell => cell.Value, StringComparer.OrdinalIgnoreCase);

    private sealed class BookingDto
    {
        public string? Id { get; set; }
        public int Year { get; set; }
        public string? Status { get; set; }
        public DateOnly? ArrivalDate { get; set; }
        public DateOnly? DepartureDate { get; set; }
        public DateOnly? ActualArrivalDate { get; set; }
        public DateOnly? ActualDepartureDate { get; set; }
    }

    private sealed class IdDto
    {
        public string? Id { get; set; }
    }

    private sealed class ExportCreated
    {
        public string ExportId { get; set; } = "";
    }

    private sealed class ImportValidationDto
    {
        public bool Valid { get; set; }
        public string PackageId { get; set; } = "";
        public List<string>? Errors { get; set; }
    }

    private sealed class ImportExecuteDto
    {
        public string ImportId { get; set; } = "";
    }

    private sealed class StatusDto
    {
        public string? Status { get; set; }
    }
}
