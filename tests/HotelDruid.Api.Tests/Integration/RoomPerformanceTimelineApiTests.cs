using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class RoomPerformanceTimelineApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-room-performance-{Guid.NewGuid()}");
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        try { Directory.Delete(_root, true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Stay_revenue_is_spread_across_stayed_nights_not_the_ledger_day()
    {
        var roomId = await CreateRoomAsync("Spread", "A", "1");
        var guestId = await CreateGuestAsync("Spread");
        await AssignNightlyTariffAsync(roomId, 100);
        var created = await PostBookingAsync(guestId, roomId, "2026-03-10", "2026-03-14", "Confirmed", 400);
        created.EnsureSuccessStatusCode();
        var stay = await created.Content.ReadFromJsonAsync<BookingDto>(Json);
        Assert.True(stay!.TariffTotalPrice > 0);

        var report = await GetTimelineAsync("from=2026-03-10&to=2026-03-14&granularity=day");
        Assert.Equal(4, report.Kpis.OccupiedNights);
        Assert.True(report.Kpis.Revenue > 0);
        Assert.Equal(4, report.Buckets.Count);
        Assert.Equal(report.Kpis.Revenue, report.Buckets.Sum(bucket => bucket.Revenue));
        Assert.All(report.Buckets, bucket => Assert.Equal(report.Buckets[0].Revenue, bucket.Revenue));
        Assert.DoesNotContain(report.Buckets, bucket => bucket.Start == new DateOnly(2026, 3, 9));
    }

    [Fact]
    public async Task NoShow_and_deleted_bookings_are_excluded_from_occupied_nights()
    {
        var roomId = await CreateRoomAsync("Skip", "A", "1");
        var guestId = await CreateGuestAsync("Skip");
        var stay = await (await PostBookingAsync(guestId, roomId, "2026-04-01", "2026-04-03", "Confirmed", 200))
            .Content.ReadFromJsonAsync<BookingDto>(Json);
        var noShow = await (await PostBookingAsync(guestId, roomId, "2026-04-05", "2026-04-07", "Confirmed", 200))
            .Content.ReadFromJsonAsync<BookingDto>(Json);
        (await _client.PostAsJsonAsync($"/api/bookings/{noShow!.Year}/{noShow.Id}/no-show", new { Notes = "Guest never arrived", Status = "NoShow" }))
            .EnsureSuccessStatusCode();
        var deleted = await (await PostBookingAsync(guestId, roomId, "2026-04-08", "2026-04-10", "Confirmed", 200))
            .Content.ReadFromJsonAsync<BookingDto>(Json);
        (await _client.DeleteAsync($"/api/bookings/{deleted!.Year}/{deleted.Id}")).EnsureSuccessStatusCode();

        var report = await GetTimelineAsync("from=2026-04-01&to=2026-04-11&granularity=day");
        Assert.Equal(2, report.Kpis.OccupiedNights);
        Assert.DoesNotContain(report.Stays, row => row.BookingId == noShow.Id);
        Assert.DoesNotContain(report.Stays, row => row.BookingId == deleted.Id);
        Assert.Contains(report.Stays, row => row.BookingId == stay!.Id);
    }

    [Fact]
    public async Task Maintenance_renovation_issue_and_legacy_null_category_are_classified()
    {
        var maintRoom = await CreateRoomAsync("Maint", "A", "1");
        var renoRoom = await CreateRoomAsync("Reno", "A", "1");
        var issueRoom = await CreateRoomAsync("Issue", "B", "2");
        var guestId = await CreateGuestAsync("Works");

        (await PostBookingAsync(guestId, maintRoom, "2026-05-01", "2026-05-03", "Maintenance", 0, notes: "Paint hallway")).EnsureSuccessStatusCode();
        (await PostBookingAsync(guestId, renoRoom, "2026-05-01", "2026-05-04", "Maintenance", 0, "Renovation", "New bathroom")).EnsureSuccessStatusCode();
        (await PostBookingAsync(guestId, issueRoom, "2026-05-01", "2026-05-02", "Maintenance", 0, "Issue", "Boiler leak")).EnsureSuccessStatusCode();

        var report = await GetTimelineAsync("from=2026-05-01&to=2026-05-04&granularity=day");
        Assert.Equal(2, report.Kpis.MaintenanceNights);
        Assert.Equal(3, report.Kpis.RenovationNights);
        Assert.Equal(1, report.Kpis.IssueNights);
        Assert.Contains(report.Stays, stay => stay.Kind == "Maintenance" && stay.Notes == "Paint hallway" && stay.ClosureCategory == "Maintenance");
        Assert.Contains(report.Stays, stay => stay.Kind == "Renovation" && stay.Notes == "New bathroom");
        Assert.Contains(report.Stays, stay => stay.Kind == "Issue" && stay.Notes == "Boiler leak");
    }

    [Fact]
    public async Task Filters_building_floor_rooms_dates_and_granularity()
    {
        var a1 = await CreateRoomAsync("A1", "A", "1");
        var a2 = await CreateRoomAsync("A2", "A", "2");
        var b1 = await CreateRoomAsync("B1", "B", "1");
        var guestId = await CreateGuestAsync("Filter");
        (await PostBookingAsync(guestId, a1, "2026-06-01", "2026-06-03", "Confirmed", 200)).EnsureSuccessStatusCode();
        (await PostBookingAsync(guestId, a2, "2026-06-01", "2026-06-02", "Confirmed", 90)).EnsureSuccessStatusCode();
        (await PostBookingAsync(guestId, b1, "2026-06-01", "2026-06-04", "Confirmed", 300)).EnsureSuccessStatusCode();

        var building = await GetTimelineAsync("from=2026-06-01&to=2026-06-04&building=A&granularity=day");
        Assert.All(building.Rooms, room => Assert.Equal("A", room.HouseNumber));
        Assert.Equal(3, building.Kpis.OccupiedNights);

        var floor = await GetTimelineAsync("from=2026-06-01&to=2026-06-04&building=A&floor=2&granularity=day");
        Assert.Single(floor.Rooms);
        Assert.Equal(a2, floor.Rooms[0].Id);
        Assert.Equal(1, floor.Kpis.OccupiedNights);

        var rooms = await GetTimelineAsync($"from=2026-06-01&to=2026-06-04&roomIds={a1},{b1}&granularity=week");
        Assert.Equal(2, rooms.Comparison.Count);
        Assert.Contains(rooms.Comparison, row => row.RoomId == a1);
        Assert.DoesNotContain(rooms.Comparison, row => row.RoomId == a2);
        Assert.NotEmpty(rooms.Buckets);

        var month = await GetTimelineAsync("from=2026-06-01&to=2026-07-01&granularity=month");
        Assert.Equal("month", month.Granularity);
        Assert.Single(month.Buckets);
        Assert.Equal(6, month.Kpis.OccupiedNights);

        var ranged = await GetTimelineAsync("from=2026-06-02&to=2026-06-03&granularity=day");
        Assert.Equal(2, ranged.Kpis.OccupiedNights);
    }

    [Fact]
    public async Task ClosureCategory_survives_zip_export_and_import()
    {
        var roomId = await CreateRoomAsync("Export", "A", "1");
        var guestId = await CreateGuestAsync("Export");
        var created = await (await PostBookingAsync(guestId, roomId, "2026-07-01", "2026-07-05", "Maintenance", 0, "Renovation", "Rewire floor"))
            .Content.ReadFromJsonAsync<BookingDto>(Json);
        Assert.Equal("Renovation", created!.ClosureCategory);

        var export = await _client.PostAsJsonAsync("/api/export/create", new { });
        export.EnsureSuccessStatusCode();
        var exportBody = await export.Content.ReadFromJsonAsync<JsonElement>();
        var exportId = exportBody.GetProperty("ExportId").GetString() ?? exportBody.GetProperty("exportId").GetString();
        await WaitUntil(async () =>
        {
            var status = await _client.GetFromJsonAsync<JsonElement>($"/api/export/{exportId}/status");
            var value = status.GetProperty("Status").GetString() ?? status.GetProperty("status").GetString();
            return value is "completed" or "failed" ? value : null;
        });
        var zip = await _client.GetByteArrayAsync($"/api/export/{exportId}/download");

        var restoreRoot = Path.Combine(Path.GetTempPath(), $"api-room-performance-restore-{Guid.NewGuid()}");
        Directory.CreateDirectory(restoreRoot);
        try
        {
            await using var restoreFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("DataRoot", restoreRoot));
            var restore = restoreFactory.CreateClient();
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(zip), "file", "hotel.zip");
            var validated = await restore.PostAsync("/api/import/validate", form);
            validated.EnsureSuccessStatusCode();
            var validation = await validated.Content.ReadFromJsonAsync<JsonElement>();
            var packageId = validation.GetProperty("PackageId").GetString() ?? validation.GetProperty("packageId").GetString();
            var started = await restore.PostAsJsonAsync($"/api/import/{packageId}/execute", new { PackageId = packageId });
            started.EnsureSuccessStatusCode();
            var job = await started.Content.ReadFromJsonAsync<JsonElement>();
            var importId = job.GetProperty("ImportId").GetString() ?? job.GetProperty("importId").GetString();
            await WaitUntil(async () =>
            {
                var status = await restore.GetFromJsonAsync<JsonElement>($"/api/import/{importId}/status");
                var value = status.GetProperty("Status").GetString() ?? status.GetProperty("status").GetString();
                return value is "completed" or "failed" ? value : null;
            });

            var bookings = await restore.GetFromJsonAsync<List<BookingDto>>("/api/bookings", Json);
            Assert.Contains(bookings!, booking => booking.ClosureCategory == "Renovation" && booking.Notes == "Rewire floor");
        }
        finally
        {
            try { Directory.Delete(restoreRoot, true); } catch { }
        }
    }

    private async Task<RoomPerformanceTimelineDto> GetTimelineAsync(string query)
    {
        var report = await _client.GetFromJsonAsync<RoomPerformanceTimelineDto>($"/api/reports/performance/rooms?{query}", Json);
        Assert.NotNull(report);
        return report!;
    }

    private async Task<string> CreateRoomAsync(string name, string house, string floor)
    {
        var response = await _client.PostAsJsonAsync("/api/rooms", new { Name = name, Capacity = 2, HouseNumber = house, FloorNumber = floor });
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        return created.GetProperty("Id").GetString() ?? created.GetProperty("id").GetString()!;
    }

    private async Task<string> CreateGuestAsync(string lastName)
    {
        var response = await _client.PostAsJsonAsync("/api/clients", new { LastName = lastName, FirstName = "Guest" });
        response.EnsureSuccessStatusCode();
        var guest = await response.Content.ReadFromJsonAsync<JsonElement>();
        return guest.GetProperty("Id").GetString() ?? guest.GetProperty("id").GetString()!;
    }

    private async Task AssignNightlyTariffAsync(string roomId, double pricePerNight)
    {
        var tariffResponse = await _client.PostAsJsonAsync("/api/tariffs", new
        {
            Name = "Spread rate",
            ApplicabilityMode = "AnyDay",
            PricePerNight = pricePerNight,
            Priority = 0,
            IsActive = true,
            TargetType = "Room"
        });
        tariffResponse.EnsureSuccessStatusCode();
        var tariff = await tariffResponse.Content.ReadFromJsonAsync<JsonElement>();
        var tariffId = tariff.GetProperty("Id").GetString() ?? tariff.GetProperty("id").GetString();
        (await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariffId, TargetType = "Room", TargetId = roomId }))
            .EnsureSuccessStatusCode();
    }

    private Task<HttpResponseMessage> PostBookingAsync(
        string guestId,
        string roomId,
        string arrival,
        string departure,
        string status,
        double price,
        string? category = null,
        string? notes = null)
        => _client.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2026,
            ClientId = guestId,
            RoomId = roomId,
            ArrivalDate = arrival,
            DepartureDate = departure,
            Status = status,
            TariffTotalPrice = price,
            ClosureCategory = category,
            Notes = notes
        });

    private static async Task WaitUntil(Func<Task<string?>> probe)
    {
        for (var i = 0; i < 40; i++)
        {
            var value = await probe();
            if (value is not null)
            {
                Assert.Equal("completed", value);
                return;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("Export did not finish.");
    }
}

[Collection("Sequential")]
public class RoomPerformanceTimelineAuthApiTests
{
    private const string Issuer = "http://127.0.0.1:9/realms/HotelDruid";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("hoteldruid-test-signing-key-32b!"));
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task Clerk_and_reports_see_occupancy_without_db_figures_admin_sees_db()
    {
        var root = Path.Combine(Path.GetTempPath(), $"api-room-performance-auth-{Guid.NewGuid()}");
        Directory.CreateDirectory(root);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", root);
            builder.UseSetting("Identity:Provider", "keycloak");
            builder.UseSetting("Identity:Issuer", Issuer);
            builder.UseSetting("Identity:Admins", "hotel-admin");
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    var config = new OpenIdConnectConfiguration { Issuer = Issuer };
                    config.SigningKeys.Add(Key);
                    options.Configuration = config;
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
                    options.TokenValidationParameters.ValidateIssuerSigningKey = true;
                    options.TokenValidationParameters.IssuerSigningKey = Key;
                    options.TokenValidationParameters.ValidateIssuer = true;
                    options.TokenValidationParameters.ValidIssuer = Issuer;
                    options.TokenValidationParameters.ValidateAudience = false;
                    options.MapInboundClaims = false;
                });
            });
        });

        var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("hotel-admin"));
        (await admin.GetAsync("/api/me")).EnsureSuccessStatusCode();

        await AssignAsync(admin, factory, "desk-clerk", "clerk");
        await AssignAsync(admin, factory, "desk-reports", "reports");

        var roomResponse = await admin.PostAsJsonAsync("/api/rooms", new { Name = "Auth", Capacity = 2 });
        roomResponse.EnsureSuccessStatusCode();
        var room = await roomResponse.Content.ReadFromJsonAsync<JsonElement>();
        var roomId = room.GetProperty("Id").GetString() ?? room.GetProperty("id").GetString();
        var guestResponse = await admin.PostAsJsonAsync("/api/clients", new { LastName = "Auth", FirstName = "Guest" });
        var guest = await guestResponse.Content.ReadFromJsonAsync<JsonElement>();
        var guestId = guest.GetProperty("Id").GetString() ?? guest.GetProperty("id").GetString();
        var tariffResponse = await admin.PostAsJsonAsync("/api/tariffs", new { Name = "AuthRate", ApplicabilityMode = "AnyDay", PricePerNight = 100, IsActive = true, TargetType = "Room", Priority = 0 });
        tariffResponse.EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/tariffs/cost-profiles", new TariffCostProfileDto(
            null, "Hotel default", "Hotel", null, null, "Default", null, null,
            10m, 0m, 0m, true, 0m, 0m, 70m, null, null))).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2026,
            ClientId = guestId,
            RoomId = roomId,
            ArrivalDate = "2026-08-01",
            DepartureDate = "2026-08-03",
            Status = "Confirmed",
            ExpectedGuestCount = 2
        })).EnsureSuccessStatusCode();

        var clerk = ClientFor(factory, "desk-clerk");
        var reports = ClientFor(factory, "desk-reports");
        foreach (var client in new[] { clerk, reports })
        {
            var overview = await client.GetAsync("/api/reports/performance");
            Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
            var timeline = await client.GetFromJsonAsync<RoomPerformanceTimelineDto>("/api/reports/performance/rooms?from=2026-08-01&to=2026-08-03&granularity=day", Json);
            Assert.NotNull(timeline);
            Assert.False(timeline!.IncludesFinancials);
            Assert.Null(timeline.Kpis.DbI);
            Assert.Null(timeline.Kpis.DbII);
            Assert.Null(timeline.Kpis.Margin);
            Assert.True(timeline.Kpis.OccupiedNights > 0);
            Assert.All(timeline.Buckets, bucket =>
            {
                Assert.Null(bucket.DbI);
                Assert.Null(bucket.DbII);
            });
        }

        var adminTimeline = await admin.GetFromJsonAsync<RoomPerformanceTimelineDto>("/api/reports/performance/rooms?from=2026-08-01&to=2026-08-03&granularity=day", Json);
        Assert.True(adminTimeline!.IncludesFinancials);
        Assert.NotNull(adminTimeline.Kpis.DbI);
        Assert.NotNull(adminTimeline.Kpis.DbII);

        try { Directory.Delete(root, true); } catch { }
    }

    private static async Task AssignAsync(HttpClient admin, WebApplicationFactory<Program> factory, string subject, string role)
    {
        var caller = ClientFor(factory, subject);
        (await caller.GetAsync("/api/me")).EnsureSuccessStatusCode();
        var principals = await admin.GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        var id = principals!.First(p => p.GetProperty("Subject").GetString() == subject).GetProperty("Id").GetString();
        (await admin.PutAsJsonAsync($"/api/access/principals/{id}/roles", new { roles = new[] { role } })).EnsureSuccessStatusCode();
    }

    private static HttpClient ClientFor(WebApplicationFactory<Program> factory, string subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject));
        return client;
    }

    private static string Token(string subject)
    {
        var token = new JwtSecurityToken(
            issuer: Issuer,
            claims: [new Claim("sub", subject), new Claim("preferred_username", subject), new Claim("iss", Issuer)],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
