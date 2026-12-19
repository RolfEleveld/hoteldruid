using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class StayIndexApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class BookingCostDto
    {
        public string? Id { get; set; }
        public int Year { get; set; }
        public string? BookingId { get; set; }
        public double? Amount { get; set; }
        public string? Description { get; set; }
    }

    private sealed class BookingGuestDto
    {
        public string? Id { get; set; }
        public int Year { get; set; }
        public string? BookingId { get; set; }
        public string? ClientId { get; set; }
        public int? GuestNumber { get; set; }
    }

    public async Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), "api-stay-index-" + Guid.NewGuid().ToString("N"));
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
    public async Task StayCharges_ReflectCreateUpdateDelete_AndYearFilter()
    {
        var breakfast = await CreateCostAsync(new { Year = 2074, BookingId = "stay-a", Description = "Breakfast" });
        var parking = await CreateCostAsync(new { Year = 2075, BookingId = "stay-b", Description = "Parking" });

        var listed = await ReadAs<List<BookingCostDto>>(await _client.GetAsync("/api/booking-costs"));
        Assert.Contains(listed!, cost => cost.Id == breakfast.Id && cost.Description == "Breakfast");
        Assert.Contains(listed!, cost => cost.Id == parking.Id && cost.Description == "Parking");

        var filtered = await ReadAs<List<BookingCostDto>>(await _client.GetAsync("/api/booking-costs?year=2074"));
        Assert.Contains(filtered!, cost => cost.Id == breakfast.Id);
        Assert.DoesNotContain(filtered!, cost => cost.Id == parking.Id);

        var byId = await ReadAs<BookingCostDto>(await _client.GetAsync($"/api/booking-costs/2074/{breakfast.Id}"));
        Assert.Equal("Breakfast", byId?.Description);

        var update = await _client.PutAsync($"/api/booking-costs/2074/{breakfast.Id}", JsonBody(new { Year = 2074, BookingId = "stay-a", Description = "Breakfast tray" }));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var updated = await ReadAs<BookingCostDto>(await _client.GetAsync($"/api/booking-costs/2074/{breakfast.Id}"));
        Assert.Equal("Breakfast tray", updated?.Description);

        var afterUpdate = await ReadAs<List<BookingCostDto>>(await _client.GetAsync("/api/booking-costs?year=2074"));
        Assert.Contains(afterUpdate!, cost => cost.Id == breakfast.Id && cost.Description == "Breakfast tray");

        var delete = await _client.DeleteAsync($"/api/booking-costs/2074/{breakfast.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/booking-costs/2074/{breakfast.Id}")).StatusCode);

        var remaining = await ReadAs<List<BookingCostDto>>(await _client.GetAsync("/api/booking-costs"));
        Assert.DoesNotContain(remaining!, cost => cost.Id == breakfast.Id);
        Assert.Contains(remaining!, cost => cost.Id == parking.Id);
    }

    [Fact]
    public async Task StayGuests_ReflectCreateUpdateDelete_AndYearFilter()
    {
        var first = await CreateGuestAsync(new { Year = 2076, BookingId = "stay-c", ClientId = "guest-c", GuestNumber = 1 });
        var second = await CreateGuestAsync(new { Year = 2077, BookingId = "stay-d", ClientId = "guest-d", GuestNumber = 1 });

        var listed = await ReadAs<List<BookingGuestDto>>(await _client.GetAsync("/api/booking-guests"));
        Assert.Contains(listed!, guest => guest.Id == first.Id && guest.ClientId == "guest-c");
        Assert.Contains(listed!, guest => guest.Id == second.Id && guest.ClientId == "guest-d");

        var filtered = await ReadAs<List<BookingGuestDto>>(await _client.GetAsync("/api/booking-guests?year=2076"));
        Assert.Contains(filtered!, guest => guest.Id == first.Id);
        Assert.DoesNotContain(filtered!, guest => guest.Id == second.Id);

        var byId = await ReadAs<BookingGuestDto>(await _client.GetAsync($"/api/booking-guests/2076/{first.Id}"));
        Assert.Equal(1, byId?.GuestNumber);

        var update = await _client.PutAsync($"/api/booking-guests/2076/{first.Id}", JsonBody(new { Year = 2076, BookingId = "stay-c", ClientId = "guest-c", GuestNumber = 2 }));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var updated = await ReadAs<BookingGuestDto>(await _client.GetAsync($"/api/booking-guests/2076/{first.Id}"));
        Assert.Equal(2, updated?.GuestNumber);

        var afterUpdate = await ReadAs<List<BookingGuestDto>>(await _client.GetAsync("/api/booking-guests?year=2076"));
        Assert.Contains(afterUpdate!, guest => guest.Id == first.Id && guest.GuestNumber == 2);

        var delete = await _client.DeleteAsync($"/api/booking-guests/2076/{first.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/booking-guests/2076/{first.Id}")).StatusCode);

        var remaining = await ReadAs<List<BookingGuestDto>>(await _client.GetAsync("/api/booking-guests"));
        Assert.DoesNotContain(remaining!, guest => guest.Id == first.Id);
        Assert.Contains(remaining!, guest => guest.Id == second.Id);
    }

    private async Task<BookingCostDto> CreateCostAsync(object body)
    {
        var response = await _client.PostAsync("/api/booking-costs", JsonBody(body));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadAs<BookingCostDto>(response);
        Assert.False(string.IsNullOrWhiteSpace(created?.Id));
        return created!;
    }

    private async Task<BookingGuestDto> CreateGuestAsync(object body)
    {
        var response = await _client.PostAsync("/api/booking-guests", JsonBody(body));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadAs<BookingGuestDto>(response);
        Assert.False(string.IsNullOrWhiteSpace(created?.Id));
        return created!;
    }

    private static StringContent JsonBody(object value)
        => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<T?> ReadAs<T>(HttpResponseMessage response)
        => JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(), Json);
}
