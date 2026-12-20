using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ClientIndexApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class ClientDto
    {
        public string? Id { get; set; }
        public string? LastName { get; set; }
        public string? FirstName { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
    }

    public async Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), "api-client-index-" + Guid.NewGuid().ToString("N"));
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
    public async Task ListAndGet_ReflectCreateUpdateDelete_AndLastNameFilter()
    {
        var rossi = await CreateGuestAsync(new { LastName = "Rossi", FirstName = "Anna", Email = "anna@example.com", Phone = "111" });
        var verdi = await CreateGuestAsync(new { LastName = "Verdi", FirstName = "Luca", Email = "luca@example.com", Phone = "222" });

        var listed = await ReadAs<List<ClientDto>>(await _client.GetAsync("/api/clients"));
        Assert.Contains(listed!, guest => guest.Id == rossi.Id && guest.LastName == "Rossi");
        Assert.Contains(listed!, guest => guest.Id == verdi.Id && guest.LastName == "Verdi");

        var filtered = await ReadAs<List<ClientDto>>(await _client.GetAsync("/api/clients?lastName=ross"));
        Assert.Single(filtered!);
        Assert.Equal(rossi.Id, filtered![0].Id);

        var byId = await ReadAs<ClientDto>(await _client.GetAsync($"/api/clients/{verdi.Id}"));
        Assert.Equal("luca@example.com", byId?.Email);

        var update = await _client.PutAsync($"/api/clients/{verdi.Id}", JsonBody(new { LastName = "Verdi", FirstName = "Luca", Email = "luca.verdi@example.com", Phone = "333" }));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var updated = await ReadAs<ClientDto>(await _client.GetAsync($"/api/clients/{verdi.Id}"));
        Assert.Equal("luca.verdi@example.com", updated?.Email);
        Assert.Equal("333", updated?.Phone);

        var afterUpdate = await ReadAs<List<ClientDto>>(await _client.GetAsync("/api/clients?lastName=verdi"));
        Assert.Single(afterUpdate!);
        Assert.Equal("luca.verdi@example.com", afterUpdate![0].Email);

        var delete = await _client.DeleteAsync($"/api/clients/{rossi.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/clients/{rossi.Id}")).StatusCode);

        var remaining = await ReadAs<List<ClientDto>>(await _client.GetAsync("/api/clients"));
        Assert.DoesNotContain(remaining!, guest => guest.Id == rossi.Id);
        Assert.Contains(remaining!, guest => guest.Id == verdi.Id);
    }

    [Fact]
    public async Task List_ByStayRange_StillFiltersGuestsOnTheDesk()
    {
        var arriving = await CreateGuestAsync(new { LastName = "ArrivingGuest" });
        var other = await CreateGuestAsync(new { LastName = "OtherGuest" });

        var arrivingStay = await _client.PostAsync("/api/bookings", JsonBody(new
        {
            Year = 2073,
            ClientId = arriving.Id,
            ArrivalDate = "2073-04-10",
            DepartureDate = "2073-04-12",
            Status = "Confirmed"
        }));
        Assert.Equal(HttpStatusCode.Created, arrivingStay.StatusCode);

        var otherStay = await _client.PostAsync("/api/bookings", JsonBody(new
        {
            Year = 2073,
            ClientId = other.Id,
            ArrivalDate = "2073-09-01",
            DepartureDate = "2073-09-03",
            Status = "Confirmed"
        }));
        Assert.Equal(HttpStatusCode.Created, otherStay.StatusCode);

        var response = await _client.GetAsync("/api/clients?from=2073-04-10&to=2073-04-10");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = await ReadAs<List<ClientDto>>(response);
        Assert.Contains(list!, guest => guest.LastName == "ArrivingGuest");
        Assert.DoesNotContain(list!, guest => guest.LastName == "OtherGuest");
    }

    private async Task<ClientDto> CreateGuestAsync(object body)
    {
        var response = await _client.PostAsync("/api/clients", JsonBody(body));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadAs<ClientDto>(response);
        Assert.False(string.IsNullOrWhiteSpace(created?.Id));
        return created!;
    }

    private static StringContent JsonBody(object value)
        => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<T?> ReadAs<T>(HttpResponseMessage response)
        => JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(), Json);
}
