using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ConfirmationCodeApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true
    };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-confirmation-code-{Guid.NewGuid():N}");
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
    public async Task Create_returns_the_base58_confirmation_code()
    {
        var stay = await CreateStayAsync("Adler", "301", new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 4));
        Assert.True(stay.ConfirmationNumber is > 0);
        Assert.Equal(ConfirmationCode.Format(stay.ConfirmationNumber!.Value), stay.ConfirmationCode);
        Assert.Matches("^[1-9A-HJ-NP-Za-km-z]{3}-[1-9A-HJ-NP-Za-km-z]{3}$", stay.ConfirmationCode);
    }

    [Fact]
    public async Task Lookup_accepts_the_code_only_with_matching_arrival_and_departure()
    {
        var arrival = new DateOnly(2027, 7, 10);
        var departure = new DateOnly(2027, 7, 13);
        var stay = await CreateStayAsync("Berg", "302", arrival, departure);
        var code = stay.ConfirmationCode!;

        var found = await _client.GetAsync($"/api/bookings/lookup?code={Uri.EscapeDataString(code)}&arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var body = await found.Content.ReadFromJsonAsync<BookingConfirmationDto>(Json);
        Assert.Equal(code, body!.Code);
        Assert.Equal(stay.Id, body.Booking.Id);
        Assert.StartsWith("data:image/png;base64,", body.QrCode);

        var spaced = await _client.GetAsync($"/api/bookings/lookup?code={Uri.EscapeDataString(code.Replace("-", " "))}&arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, spaced.StatusCode);

        var wrongArrival = await _client.GetAsync($"/api/bookings/lookup?code={Uri.EscapeDataString(code)}&arrival={arrival.AddDays(1):yyyy-MM-dd}&departure={departure:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.NotFound, wrongArrival.StatusCode);

        var wrongDeparture = await _client.GetAsync($"/api/bookings/lookup?code={Uri.EscapeDataString(code)}&arrival={arrival:yyyy-MM-dd}&departure={departure.AddDays(1):yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.NotFound, wrongDeparture.StatusCode);
    }

    [Fact]
    public async Task Lookup_refuses_a_code_without_both_dates()
    {
        var stay = await CreateStayAsync("Keller", "303", new DateOnly(2027, 8, 1), new DateOnly(2027, 8, 3));
        var code = stay.ConfirmationCode!;

        var missing = await _client.GetAsync($"/api/bookings/lookup?code={Uri.EscapeDataString(code)}");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var noCode = await _client.GetAsync("/api/bookings/lookup?arrival=2027-08-01&departure=2027-08-03");
        Assert.Equal(HttpStatusCode.BadRequest, noCode.StatusCode);
    }

    [Fact]
    public async Task Lookup_is_case_sensitive_and_rejects_invalid_characters()
    {
        BookingDto? stay = null;
        for (var i = 0; i < 80; i++)
        {
            var arrivalDay = new DateOnly(2027, 9, 1).AddDays(i);
            stay = await CreateStayAsync("Meier" + i, "304-" + i, arrivalDay, arrivalDay.AddDays(1));
            if (stay.ConfirmationCode!.Any(char.IsLetter))
                break;
        }

        Assert.NotNull(stay);
        Assert.Contains(stay!.ConfirmationCode!, c => char.IsLetter(c));
        var arrival = stay.ArrivalDate!.Value;
        var departure = stay.DepartureDate!.Value;
        var code = stay.ConfirmationCode!;
        var flipped = FlipCase(code);
        Assert.NotEqual(code, flipped);
        var wrongCase = await _client.GetAsync($"/api/bookings/lookup?code={Uri.EscapeDataString(flipped)}&arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.NotFound, wrongCase.StatusCode);

        var invalid = await _client.GetAsync($"/api/bookings/lookup?code=000-000&arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Confirmation_endpoint_returns_the_code_and_qr_for_the_stay()
    {
        var stay = await CreateStayAsync("Schulz", "305", new DateOnly(2027, 10, 1), new DateOnly(2027, 10, 5));
        var response = await _client.GetAsync($"/api/bookings/{stay.Year}/{stay.Id}/confirmation");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<BookingConfirmationDto>(Json);
        Assert.Equal(stay.ConfirmationCode, body!.Code);
        Assert.StartsWith("data:image/png;base64,", body.QrCode);
        Assert.Equal(stay.Id, body.Booking.Id);
    }

    [Fact]
    public async Task Rendered_confirmation_prints_the_code_and_qr()
    {
        var stay = await CreateStayAsync("Vogel", "306", new DateOnly(2027, 11, 1), new DateOnly(2027, 11, 4));
        var html = await _client.GetStringAsync($"/api/documents/render/booking-confirmation/1?bookingId={stay.Id}&year={stay.Year}&format=html");
        Assert.Contains(stay.ConfirmationCode!, html);
        Assert.Contains("data:image/png;base64,", html);
        Assert.DoesNotContain("{{Booking.ConfirmationCode}}", html);
        Assert.DoesNotContain("{{Booking.ConfirmationQrCode}}", html);

        var email = await _client.GetStringAsync($"/api/documents/render/email-confirmation/1?bookingId={stay.Id}&year={stay.Year}&format=html");
        Assert.Contains(stay.ConfirmationCode!, email);
        Assert.Contains("data:image/png;base64,", email);
    }

    [Fact]
    public async Task Two_stays_receive_different_codes_and_keep_them_after_confirm()
    {
        var first = await CreateStayAsync("One", "307", new DateOnly(2027, 12, 1), new DateOnly(2027, 12, 3), "Incoming");
        var second = await CreateStayAsync("Two", "308", new DateOnly(2027, 12, 1), new DateOnly(2027, 12, 3), "Incoming");
        Assert.NotEqual(first.ConfirmationCode, second.ConfirmationCode);

        var confirm = await _client.PostAsync($"/api/bookings/{first.Year}/{first.Id}/confirm", null);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var confirmed = await confirm.Content.ReadFromJsonAsync<BookingDto>(Json);
        Assert.Equal(first.ConfirmationCode, confirmed!.ConfirmationCode);
        Assert.Equal(first.ConfirmationNumber, confirmed.ConfirmationNumber);
    }

    private async Task<BookingDto> CreateStayAsync(string lastName, string roomName, DateOnly arrival, DateOnly departure, string status = "Confirmed")
    {
        var roomResponse = await _client.PostAsJsonAsync("/api/rooms", new { Name = roomName, Capacity = 2, HasBeds = "S" }, Json);
        Assert.Equal(HttpStatusCode.Created, roomResponse.StatusCode);
        var room = await roomResponse.Content.ReadFromJsonAsync<IdRow>(Json);

        var guestResponse = await _client.PostAsJsonAsync("/api/clients", new { LastName = lastName }, Json);
        Assert.True(guestResponse.IsSuccessStatusCode, await guestResponse.Content.ReadAsStringAsync());
        var guest = await guestResponse.Content.ReadFromJsonAsync<IdRow>(Json);

        var created = await _client.PostAsJsonAsync("/api/bookings", new BookingDto(
            Year: arrival.Year,
            ClientId: guest!.Id,
            RoomId: room!.Id,
            Status: status,
            ArrivalDate: arrival,
            DepartureDate: departure,
            ExpectedGuestCount: 1,
            Source: "desk"), Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<BookingDto>(Json))!;
    }

    private static string FlipCase(string code)
        => new(code.Select(c => char.IsLetter(c) ? (char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)) : c).ToArray());

    private sealed class IdRow
    {
        public string? Id { get; set; }
    }
}
