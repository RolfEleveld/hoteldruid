using System.Net.Http.Json;
using System.Text.Json;

namespace HotelDruid.Playwright.Tests;

public sealed class DeskApi(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<StayScenario> SeedStayCatalogAsync(string suffix, decimal pricePerNight = 100m)
    {
        var roomName = "E2E-" + suffix;
        var lastName = "Guest" + suffix;
        var firstName = "Play";
        var tariffName = "Rack " + suffix;

        var room = await PostAsync<RoomResponse>("/api/rooms", new
        {
            Name = roomName,
            Capacity = 2,
            HasBeds = "S"
        });
        var roomId = room.Id ?? roomName;

        var tariff = await PostAsync<TariffResponse>("/api/tariffs", new
        {
            Name = tariffName,
            ApplicabilityMode = "AnyDay",
            PricePerNight = (double)pricePerNight,
            Priority = 1,
            IsActive = true,
            TargetType = "Room",
            RateUnit = "Daily"
        });
        if (string.IsNullOrWhiteSpace(tariff.Id))
            throw new InvalidOperationException("The tariff was created without an id.");

        await PostAsync<object>("/api/tariff-assignments", new
        {
            TariffId = tariff.Id,
            TargetType = "Room",
            TargetId = roomId
        });

        var client = await PostAsync<ClientResponse>("/api/clients", new
        {
            LastName = lastName,
            FirstName = firstName
        });
        if (string.IsNullOrWhiteSpace(client.Id))
            throw new InvalidOperationException("The guest was created without an id.");

        return new StayScenario(suffix, roomId, roomName, tariff.Id, tariffName, client.Id, lastName, firstName, pricePerNight);
    }

    public async Task<BookingResponse> FindBookingByClientAsync(string clientId)
    {
        var bookings = await GetAsync<List<BookingResponse>>("/api/bookings?clientId=" + Uri.EscapeDataString(clientId))
            ?? [];
        var booking = bookings.FirstOrDefault(item => string.Equals(item.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
        if (booking?.Id is null)
            throw new InvalidOperationException("No booking was stored for guest " + clientId + ".");
        return booking;
    }

    public Task<FinanceSummary> GetFinanceAsync(int year, string bookingId)
        => GetRequiredAsync<FinanceSummary>($"/api/bookings/{year}/{Uri.EscapeDataString(bookingId)}/finance");

    public async Task<List<LedgerLine>> GetLedgerAsync(string bookingId, DateOnly from, DateOnly to)
        => await GetAsync<List<LedgerLine>>(
            $"/api/ledger/lines?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&bookingId={Uri.EscapeDataString(bookingId)}")
            ?? [];

    public Task<BookingResponse> GetBookingAsync(int year, string bookingId)
        => GetRequiredAsync<BookingResponse>($"/api/bookings/{year}/{Uri.EscapeDataString(bookingId)}");

    public async Task<List<BillingDocumentResponse>> GetBillingDocumentsAsync(int year, string bookingId)
        => await GetAsync<List<BillingDocumentResponse>>(
            $"/api/billing/documents?bookingId={Uri.EscapeDataString(bookingId)}&year={year}")
            ?? [];

    public async Task<BookingResponse> CreateGroupedStayAsync(StayScenario stay, DateOnly arrival, DateOnly departure, string groupCode)
        => await PostAsync<BookingResponse>("/api/bookings", new
        {
            Year = arrival.Year,
            ClientId = stay.ClientId,
            RoomId = stay.RoomId,
            ArrivalDate = arrival.ToString("yyyy-MM-dd"),
            DepartureDate = departure.ToString("yyyy-MM-dd"),
            Status = "Confirmed",
            ExpectedGuestCount = 1,
            GroupCode = groupCode,
            GroupName = groupCode
        });

    public async Task<JsonElement> GetConfigurationAsync()
        => await GetRequiredAsync<JsonElement>("/api/system/configuration");

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await http.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(path + " failed: " + (int)response.StatusCode + " " + text);
        if (typeof(T) == typeof(object) || string.IsNullOrWhiteSpace(text))
            return default!;
        return JsonSerializer.Deserialize<T>(text, Json)
            ?? throw new InvalidOperationException(path + " returned an empty body.");
    }

    private async Task<T?> GetAsync<T>(string path)
    {
        var response = await http.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(path + " failed: " + (int)response.StatusCode + " " + text);
        return JsonSerializer.Deserialize<T>(text, Json);
    }

    private async Task<T> GetRequiredAsync<T>(string path)
        => await GetAsync<T>(path) ?? throw new InvalidOperationException(path + " returned an empty body.");
}

public sealed record StayScenario(
    string Suffix,
    string RoomId,
    string RoomName,
    string TariffId,
    string TariffName,
    string ClientId,
    string LastName,
    string FirstName,
    decimal PricePerNight)
{
    public string GuestDisplay => LastName + " " + FirstName;
}

public sealed record RoomResponse(string? Id, string? Name);
public sealed record TariffResponse(string? Id, string? Name);
public sealed record ClientResponse(string? Id, string? LastName, string? FirstName);
public sealed record BookingResponse(
    string? Id,
    int Year,
    string? ClientId,
    string? RoomId,
    DateOnly? ArrivalDate,
    DateOnly? DepartureDate,
    string? Status,
    string? TariffId,
    double? TariffTotalPrice,
    DateOnly? ActualArrivalDate,
    DateOnly? ActualDepartureDate);
public sealed record FinanceSummary(
    string BookingId,
    int Year,
    decimal StayTotal,
    decimal ExtraTotal,
    decimal ChargesTotal,
    decimal PrepaidAmount,
    decimal PaymentsTotal,
    decimal RefundsTotal,
    decimal DepositsHeld,
    decimal TotalDue,
    string Currency,
    string? TariffId,
    string? TariffName,
    int Nights);
public sealed record LedgerLine(
    string? Id,
    string? EntryType,
    string? BookingId,
    string? AccountCode,
    decimal Debit,
    decimal Credit,
    string? CreatedBy);

public sealed record BillingDocumentResponse(string? Id, string? Number, string? State, string? Type);
