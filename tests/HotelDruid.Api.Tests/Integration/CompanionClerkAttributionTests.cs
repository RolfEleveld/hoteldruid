using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Mcp;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class CompanionClerkAttributionTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _desk = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-companion-clerk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _desk = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _desk.Dispose();
        _factory.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Companion_payment_deposit_and_desk_sale_keep_the_signed_in_clerk()
    {
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow);
        var configured = await _desk.PutAsJsonAsync("/api/system/configuration", new
        {
            Id = "system",
            DefaultCurrency = "EUR",
            DefaultYear = arrival.Year
        }, Json);
        Assert.True(configured.IsSuccessStatusCode, await configured.Content.ReadAsStringAsync());

        var room = await CreateRoomAsync("811");
        var guest = await CreateGuestAsync("Clerk", "Nora");
        var bookingId = await CreateStayAsync(guest, room, arrival, arrival.AddDays(2));
        var checkIn = await _desk.PostAsJsonAsync($"/api/bookings/{arrival.Year}/{bookingId}/check-in", new
        {
            ActualArrivalDate = arrival.ToString("yyyy-MM-dd"),
            ActualGuestCount = 1
        }, Json);
        Assert.True(checkIn.IsSuccessStatusCode, await checkIn.Content.ReadAsStringAsync());

        var companion = Companion("Maria Rossi");
        var finance = new FinanceTools(companion);

        var paid = await finance.Pay(bookingId, 25m, "payment", "Card at the desk", method: "card", reference: "CL20261228");
        Assert.True(paid.Ok, paid.Summary);
        var deposit = await finance.Pay(bookingId, 40m, "deposit", "Cash deposit", method: "cash");
        Assert.True(deposit.Ok, deposit.Summary);
        var sale = await finance.Sell("Minibar", 8m, bookingId);
        Assert.True(sale.Ok, sale.Summary + " " + sale.Next);

        var transactions = await _desk.GetFromJsonAsync<List<Tx>>(
            $"/api/bookings/{arrival.Year}/{bookingId}/transactions", Json) ?? [];
        Assert.Contains(transactions, row => row.Type == "payment" && row.CreatedBy == "Maria Rossi");
        Assert.Contains(transactions, row => row.Type == "deposit" && row.CreatedBy == "Maria Rossi");

        var ledger = await _desk.GetFromJsonAsync<List<LedgerLine>>(
            $"/api/ledger/lines?from={arrival.AddDays(-1):yyyy-MM-dd}&to={arrival.AddDays(1):yyyy-MM-dd}&bookingId={bookingId}", Json) ?? [];
        Assert.Contains(ledger, line => line.EntryType == "booking_extra_charge" && line.CreatedBy == "Maria Rossi");
        Assert.All(
            ledger.Where(line => line.EntryType is "booking_payment" or "booking_deposit" or "booking_extra_charge"),
            line => Assert.Equal("Maria Rossi", line.CreatedBy));
    }

    private HotelClient Companion(string clerk)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[DeskUserNames.HeaderName] = clerk;
        return new HotelClient(_factory.CreateClient(), new HttpContextAccessor { HttpContext = context });
    }

    private async Task<string> CreateRoomAsync(string name)
    {
        var response = await _desk.PostAsJsonAsync("/api/rooms", new { Name = name, Capacity = 2, HasBeds = "S" }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return ReadId(doc.RootElement);
    }

    private async Task<string> CreateGuestAsync(string lastName, string firstName)
    {
        var response = await _desk.PostAsJsonAsync("/api/clients", new { LastName = lastName, FirstName = firstName }, Json);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return ReadId(doc.RootElement);
    }

    private async Task<string> CreateStayAsync(string guestId, string roomId, DateOnly arrival, DateOnly departure)
    {
        var response = await _desk.PostAsJsonAsync("/api/bookings", new
        {
            Year = arrival.Year,
            ClientId = guestId,
            RoomId = roomId,
            ArrivalDate = arrival.ToString("yyyy-MM-dd"),
            DepartureDate = departure.ToString("yyyy-MM-dd"),
            Status = "Confirmed",
            ExpectedGuestCount = 1
        }, Json);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return ReadId(doc.RootElement);
    }

    private static string ReadId(JsonElement element)
        => element.TryGetProperty("id", out var camel) ? camel.GetString()!
            : element.GetProperty("Id").GetString()!;

    private sealed class Tx
    {
        public string? Type { get; set; }
        public string? CreatedBy { get; set; }
    }

    private sealed class LedgerLine
    {
        public string? EntryType { get; set; }
        public string? CreatedBy { get; set; }
    }
}
