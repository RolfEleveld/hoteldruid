using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class BookingIndexApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class BookingDto
    {
        public string? Id { get; set; }
        public int Year { get; set; }
        public string? ClientId { get; set; }
        public string? Notes { get; set; }
        public string? Status { get; set; }
        public string? GroupCode { get; set; }
    }

    private sealed class CancelledDto
    {
        public string? Id { get; set; }
        public string? BookingId { get; set; }
        public int Year { get; set; }
    }

    private sealed class ExpenseDto
    {
        public string? Id { get; set; }
        public int Year { get; set; }
        public string? Description { get; set; }
        public double? Amount { get; set; }
    }

    private sealed class StayGroupDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public int RoomCount { get; set; }
    }

    public async Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), "api-booking-index-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDataRoot);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("DataRoot", _testDataRoot));
        _client = _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_testDataRoot))
        {
            try { Directory.Delete(_testDataRoot, true); } catch { }
        }
        await Task.CompletedTask;
    }

    [Fact]
    public async Task StaysCancelledExpensesAndGroups_ReflectWritesAndFilters()
    {
        var guest = await CreateAsync("/api/clients", new { LastName = "Rossi" });
        var stay = await CreateBookingAsync(new
        {
            Year = 2078,
            ClientId = guest.Id,
            ArrivalDate = "2078-04-10",
            DepartureDate = "2078-04-12",
            Status = "Confirmed",
            Notes = "Window",
            GroupCode = "party-1",
            GroupName = "Rossi party"
        });

        var listed = await ReadAs<List<BookingDto>>(await _client.GetAsync("/api/bookings?year=2078"));
        Assert.Contains(listed!, booking => booking.Id == stay.Id && booking.Notes == "Window");

        var update = await _client.PutAsync($"/api/bookings/2078/{stay.Id}", JsonBody(new
        {
            Year = 2078,
            ClientId = guest.Id,
            ArrivalDate = "2078-04-10",
            DepartureDate = "2078-04-12",
            Status = "Confirmed",
            Notes = "Quiet room",
            GroupCode = "party-1",
            GroupName = "Rossi party"
        }));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = await ReadAs<BookingDto>(await _client.GetAsync($"/api/bookings/2078/{stay.Id}"));
        Assert.Equal("Quiet room", updated?.Notes);

        var groups = await ReadAs<List<StayGroupDto>>(await _client.GetAsync("/api/stay-groups"));
        Assert.Contains(groups!, group => group.Id == "party-1" && group.RoomCount >= 1);

        var expense = await CreateAsync("/api/expenses", new { Year = 2078, Description = "Soap", Amount = 5.0, Date = "2078-04-10" });
        var expenses = await ReadAs<List<ExpenseDto>>(await _client.GetAsync("/api/expenses?year=2078"));
        Assert.Contains(expenses!, row => row.Id == expense.Id && row.Description == "Soap");

        var cancel = await _client.PostAsync($"/api/bookings/2078/{stay.Id}/cancel", JsonBody(new { }));
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var cancelled = await ReadAs<List<CancelledDto>>(await _client.GetAsync("/api/cancelled-bookings?year=2078"));
        Assert.Contains(cancelled!, row => row.BookingId == stay.Id);

        var remaining = await ReadAs<List<BookingDto>>(await _client.GetAsync("/api/bookings?year=2078"));
        Assert.DoesNotContain(remaining!, booking => booking.Id == stay.Id);

        var deleteExpense = await _client.DeleteAsync($"/api/expenses/2078/{expense.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteExpense.StatusCode);
        var expensesAfter = await ReadAs<List<ExpenseDto>>(await _client.GetAsync("/api/expenses?year=2078"));
        Assert.DoesNotContain(expensesAfter!, row => row.Id == expense.Id);
    }

    private async Task<BookingDto> CreateBookingAsync(object body)
    {
        var response = await _client.PostAsync("/api/bookings", JsonBody(body));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadAs<BookingDto>(response);
        Assert.False(string.IsNullOrWhiteSpace(created?.Id));
        return created!;
    }

    private async Task<BookingDto> CreateAsync(string path, object body)
    {
        var response = await _client.PostAsync(path, JsonBody(body));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var created = await ReadAs<BookingDto>(response);
        Assert.False(string.IsNullOrWhiteSpace(created?.Id));
        return created!;
    }

    private static StringContent JsonBody(object value)
        => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<T?> ReadAs<T>(HttpResponseMessage response)
        => JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(), Json);
}
