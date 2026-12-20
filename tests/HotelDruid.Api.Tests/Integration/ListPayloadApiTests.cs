using System.Net;
using System.Text;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ListPayloadApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class NamedDto
    {
        public string? Id { get; set; }
        public string? LastName { get; set; }
        public string? Notes { get; set; }
        public string? Description { get; set; }
        public string? BookingId { get; set; }
        public int Year { get; set; }
        public decimal Debit { get; set; }
    }

    public async Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), "api-list-payload-" + Guid.NewGuid().ToString("N"));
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
    public async Task WarmLists_StayCurrentAfterWritesDeletesAndStoreImports()
    {
        var guest = await CreateAsync("/api/clients", new { LastName = "Neri", FirstName = "Ada" });
        var stay = await CreateAsync("/api/bookings", new
        {
            Year = 2081,
            ClientId = guest.Id,
            ArrivalDate = "2081-05-01",
            DepartureDate = "2081-05-03",
            Status = "Confirmed",
            Notes = "Cached stay"
        });
        var cost = await CreateAsync("/api/booking-costs", new { Year = 2081, BookingId = stay.Id, Description = "Breakfast", Amount = 8.0 });
        var occupant = await CreateAsync("/api/booking-guests", new { Year = 2081, BookingId = stay.Id, ClientId = guest.Id, GuestNumber = 1 });
        var expense = await CreateAsync("/api/expenses", new { Year = 2081, Description = "Soap", Amount = 4.0, Date = "2081-05-01" });

        await AssertListContains("/api/clients", guest.Id);
        await AssertListContains("/api/bookings", stay.Id);
        await AssertListContains("/api/booking-costs", cost.Id);
        await AssertListContains("/api/booking-guests", occupant.Id);
        await AssertListContains("/api/expenses", expense.Id);

        var warmClients = await _client.GetStringAsync("/api/clients");
        var warmAgain = await _client.GetStringAsync("/api/clients");
        Assert.Equal(warmClients, warmAgain);

        var updateGuest = await _client.PutAsync($"/api/clients/{guest.Id}", JsonBody(new { LastName = "Neri", FirstName = "Ada", Notes = "Updated" }));
        Assert.Equal(HttpStatusCode.OK, updateGuest.StatusCode);
        var guestsAfterUpdate = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/clients"));
        Assert.Contains(guestsAfterUpdate!, row => row.Id == guest.Id && row.Notes == "Updated");

        var filtered = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/clients?lastName=ner"));
        Assert.Contains(filtered!, row => row.Id == guest.Id);
        var otherYear = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/booking-costs?year=2080"));
        Assert.DoesNotContain(otherYear!, row => row.Id == cost.Id);
        var sameYear = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/booking-costs?year=2081"));
        Assert.Contains(sameYear!, row => row.Id == cost.Id);

        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var importedId = "importedguest1";
        await store.PutAsync("clients", importedId, new ClientStorageModel { LastName = "Imported", FirstName = "Guest" }, "Imported_guest");
        var afterImport = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/clients"));
        Assert.Contains(afterImport!, row => row.Id == importedId && row.LastName == "Imported");

        var cancel = await _client.PostAsync($"/api/bookings/2081/{stay.Id}/cancel", JsonBody(new { }));
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());
        var cancelled = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/cancelled-bookings"));
        Assert.Contains(cancelled!, row => row.BookingId == stay.Id);
        var staysAfterCancel = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/bookings"));
        Assert.DoesNotContain(staysAfterCancel!, row => row.Id == stay.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/booking-costs/2081/{cost.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/booking-guests/2081/{occupant.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/expenses/2081/{expense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/clients/{guest.Id}")).StatusCode);

        Assert.DoesNotContain((await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/booking-costs")))!, row => row.Id == cost.Id);
        Assert.DoesNotContain((await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/booking-guests")))!, row => row.Id == occupant.Id);
        Assert.DoesNotContain((await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/expenses")))!, row => row.Id == expense.Id);
        Assert.DoesNotContain((await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/clients")))!, row => row.Id == guest.Id);
    }

    [Fact]
    public async Task LedgerLines_RefreshAfterAPost_AndKeepRangeFilters()
    {
        var stay = await CreateAsync("/api/bookings", new
        {
            Year = 2026,
            ClientId = "guest-ledger-cache",
            ArrivalDate = "2026-05-15",
            DepartureDate = "2026-05-17",
            Status = "Confirmed"
        });

        var before = await _client.GetAsync("/api/ledger/lines?from=2016-01-01&to=2036-12-31");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var warm = await _client.GetStringAsync("/api/ledger/lines?from=2016-01-01&to=2036-12-31");
        Assert.Equal(warm, await _client.GetStringAsync("/api/ledger/lines?from=2016-01-01&to=2036-12-31"));

        var payment = await _client.PostAsync(
            $"/api/bookings/2026/{stay.Id}/transactions",
            JsonBody(new { type = "payment", amount = 25m, description = "Payload cache payment", timestamp = "2026-05-15T09:00:00Z" }));
        Assert.Equal(HttpStatusCode.Created, payment.StatusCode);

        var after = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/ledger/lines?from=2016-01-01&to=2036-12-31"));
        Assert.Contains(after!, line => line.BookingId == stay.Id && line.Debit == 25m);

        var filtered = await ReadAs<List<NamedDto>>(await _client.GetAsync($"/api/ledger/lines?from=2016-01-01&to=2036-12-31&bookingId={stay.Id}"));
        Assert.All(filtered!, line => Assert.Equal(stay.Id, line.BookingId));
        Assert.Contains(filtered!, line => line.Debit == 25m);

        var outside = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/ledger/lines?from=2024-01-01&to=2024-12-31"));
        Assert.DoesNotContain(outside!, line => line.BookingId == stay.Id);
    }

    [Fact]
    public async Task GetById_StillReturnsAnIsolatedCloneAfterAWarmList()
    {
        var guest = await CreateAsync("/api/clients", new { LastName = "CloneSafe", FirstName = "Mia" });
        await _client.GetAsync("/api/clients");

        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var first = await store.GetAsync<ClientStorageModel>("clients", guest.Id!);
        Assert.NotNull(first);
        first!.LastName = "Mutated";

        var listed = await ReadAs<List<NamedDto>>(await _client.GetAsync("/api/clients"));
        Assert.Contains(listed!, row => row.Id == guest.Id && row.LastName == "CloneSafe");
        var again = await store.GetAsync<ClientStorageModel>("clients", guest.Id!);
        Assert.Equal("CloneSafe", again?.LastName);
    }

    private async Task AssertListContains(string path, string? id)
    {
        var first = await ReadAs<List<NamedDto>>(await _client.GetAsync(path));
        Assert.Contains(first!, row => row.Id == id);
        var second = await ReadAs<List<NamedDto>>(await _client.GetAsync(path));
        Assert.Contains(second!, row => row.Id == id);
    }

    private async Task<NamedDto> CreateAsync(string path, object body)
    {
        var response = await _client.PostAsync(path, JsonBody(body));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var created = await ReadAs<NamedDto>(response);
        Assert.False(string.IsNullOrWhiteSpace(created?.Id));
        return created!;
    }

    private static StringContent JsonBody(object value)
        => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<T?> ReadAs<T>(HttpResponseMessage response)
        => JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(), Json);
}
