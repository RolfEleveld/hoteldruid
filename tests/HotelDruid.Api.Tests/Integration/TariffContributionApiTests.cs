using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Channels;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Xunit;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class TariffContributionApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-tariff-contribution-{Guid.NewGuid()}");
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
    public async Task Cost_collections_round_trip_through_crud_and_zip_export_import()
    {
        var tariffId = await CreateTariffAsync("Rack", 120);
        var profileResponse = await _client.PostAsJsonAsync("/api/tariffs/cost-profiles", new TariffCostProfileDto(
            null, "Hotel default", "Hotel", null, null, "Default", null, null,
            18m, 4m, 6m, true, 800m, 400m, 65m, null, null));
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<TariffCostProfileDto>();
        Assert.False(string.IsNullOrWhiteSpace(profile!.Id));

        var overrideResponse = await _client.PostAsJsonAsync("/api/tariffs/cost-overrides", new TariffCostOverrideDto(
            null, tariffId, 7m, 0m, 2m, 1m, "Booking.com", null, null));
        overrideResponse.EnsureSuccessStatusCode();

        var commissions = await _client.GetFromJsonAsync<List<TariffChannelCommissionDto>>("/api/tariffs/channel-commissions");
        Assert.Contains(commissions!, c => c.ChannelKey == "Direct");
        Assert.Contains(commissions!, c => c.ChannelKey == "Booking.com");

        var listed = await _client.GetFromJsonAsync<List<TariffCostProfileDto>>("/api/tariffs/cost-profiles");
        Assert.Contains(listed!, p => p.Name == "Hotel default");

        var export = await _client.PostAsJsonAsync("/api/export/create", new { });
        export.EnsureSuccessStatusCode();
        var exportBody = await export.Content.ReadFromJsonAsync<JsonElement>();
        var exportId = exportBody.GetProperty("ExportId").GetString() ?? exportBody.GetProperty("exportId").GetString();
        var zip = await _client.GetByteArrayAsync($"/api/export/{exportId}/download");
        Assert.True(zip.Length > 0);

        var restoreRoot = Path.Combine(Path.GetTempPath(), $"api-tariff-restore-{Guid.NewGuid()}");
        Directory.CreateDirectory(restoreRoot);
        await using var restoreFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("DataRoot", restoreRoot));
        var restore = restoreFactory.CreateClient();
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Add(file, "file", "hotel.zip");
        var validate = await restore.PostAsync("/api/import/validate", content);
        validate.EnsureSuccessStatusCode();
        var validation = await validate.Content.ReadFromJsonAsync<JsonElement>();
        var packageId = validation.GetProperty("PackageId").GetString() ?? validation.GetProperty("packageId").GetString();
        var execute = await restore.PostAsJsonAsync($"/api/import/{packageId}/execute", new { PackageId = packageId });
        execute.EnsureSuccessStatusCode();
        var job = await execute.Content.ReadFromJsonAsync<JsonElement>();
        var importId = job.GetProperty("ImportId").GetString() ?? job.GetProperty("importId").GetString();
        for (var i = 0; i < 40; i++)
        {
            var status = await restore.GetFromJsonAsync<JsonElement>($"/api/import/{importId}/status");
            var state = status.GetProperty("Status").GetString() ?? status.GetProperty("status").GetString();
            if (state is "completed" or "failed")
            {
                Assert.Equal("completed", state);
                break;
            }
            await Task.Delay(250);
        }

        var restoredProfiles = await restore.GetFromJsonAsync<List<TariffCostProfileDto>>("/api/tariffs/cost-profiles");
        var restoredOverrides = await restore.GetFromJsonAsync<List<TariffCostOverrideDto>>("/api/tariffs/cost-overrides");
        var restoredCommissions = await restore.GetFromJsonAsync<List<TariffChannelCommissionDto>>("/api/tariffs/channel-commissions");
        Assert.Contains(restoredProfiles!, p => p.VariableCostPerRoomNight == 18m);
        Assert.Contains(restoredOverrides!, o => o.DefaultChannel == "Booking.com");
        Assert.Contains(restoredCommissions!, c => c.ChannelKey == "Expedia");

        restore.Dispose();
        try { Directory.Delete(restoreRoot, true); } catch { }
    }

    [Fact]
    public async Task Preview_uses_vat_exclusive_net_and_reports_advisory()
    {
        await _client.PostAsJsonAsync("/api/tariffs/cost-profiles", new TariffCostProfileDto(
            null, "Hotel default", "Hotel", null, null, "Default", null, null,
            10m, 0m, 0m, true, 0m, 0m, 70m, null, null));
        var tariffId = await CreateTariffAsync("Preview", 100);
        var preview = await _client.PostAsJsonAsync("/api/tariffs/contribution-preview",
            new TariffContributionPreviewRequest(tariffId, 100m, 1, 1));
        preview.EnsureSuccessStatusCode();
        var body = await preview.Content.ReadFromJsonAsync<TariffContributionBreakdownDto>();
        Assert.NotNull(body);
        Assert.True(body!.NetRevenue > 0);
        Assert.Contains(body.Advisory, new[] { "Red", "Amber", "Green", "Grey" });
        Assert.NotEmpty(body.ChannelComparison);
        Assert.True(body.FloorRate >= 0);
    }

    [Fact]
    public async Task Relationships_detect_booker_and_channel_tariffs()
    {
        var tariffId = await CreateTariffAsync("OTA Rack", 140);
        var roomId = await CreateRoomAsync("C1");
        await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariffId, TargetType = "Room", TargetId = roomId });

        var bookerResponse = await _client.PostAsJsonAsync("/api/clients", new
        {
            LastName = "Agency",
            FirstName = "Nord",
            CommissionPercent = 12m,
            DiscountPercent = 5m
        });
        bookerResponse.EnsureSuccessStatusCode();
        var booker = await bookerResponse.Content.ReadFromJsonAsync<JsonElement>();
        var bookerId = booker.GetProperty("Id").GetString() ?? booker.GetProperty("id").GetString();

        var guestResponse = await _client.PostAsJsonAsync("/api/clients", new { LastName = "Guest", FirstName = "Ada" });
        guestResponse.EnsureSuccessStatusCode();
        var guest = await guestResponse.Content.ReadFromJsonAsync<JsonElement>();
        var guestId = guest.GetProperty("Id").GetString() ?? guest.GetProperty("id").GetString();

        var booking = await _client.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2027,
            ClientId = guestId,
            BookerId = bookerId,
            RoomId = roomId,
            ArrivalDate = "2027-06-01",
            DepartureDate = "2027-06-03",
            TariffId = tariffId,
            TariffTotalPrice = 280,
            Source = "booking.com"
        });
        booking.EnsureSuccessStatusCode();

        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var offerId = await store.CreateAsync("channel_offers", "offer-ota", new ChannelOffer
        {
            Name = "Booking rack",
            RoomTypeId = "rt1",
            TariffId = tariffId,
            Enabled = true
        });
        await store.CreateAsync("channel_sets", "set-booking", new ChannelSet
        {
            Name = "Booking.com set",
            ChannelId = "booking.com",
            OfferIds = [offerId],
            Enabled = true
        });
        await store.CreateAsync("channels", "booking.com", new ChannelRecord
        {
            Id = "booking.com",
            Name = "Booking.com",
            Connector = "booking.com",
            Enabled = true
        });

        var relationship = await _client.GetFromJsonAsync<TariffRelationshipDto>($"/api/tariffs/{tariffId}/relationships");
        Assert.True(relationship!.IsBookerRelated);
        Assert.Contains(relationship.Bookers, b => b.BookerId == bookerId && b.CommissionPercent == 12m);
        Assert.True(relationship.IsChannelBookingTariff);
        Assert.Contains(relationship.Channels, c => c.ChannelName.Contains("Booking", StringComparison.OrdinalIgnoreCase) || c.ChannelId.Contains("booking", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Analytics_include_sum_contribution_future_plan_and_growth()
    {
        await _client.PostAsJsonAsync("/api/tariffs/cost-profiles", new TariffCostProfileDto(
            null, "Hotel default", "Hotel", null, null, "Default", null, null,
            12m, 0m, 0m, true, 100m, 50m, 60m, null, null));
        var tariffId = await CreateTariffAsync("Plan", 150);
        var roomId = await CreateRoomAsync("P1");
        await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariffId, TargetType = "Room", TargetId = roomId });
        var guestResponse = await _client.PostAsJsonAsync("/api/clients", new { LastName = "Plan", FirstName = "Guest" });
        var guest = await guestResponse.Content.ReadFromJsonAsync<JsonElement>();
        var guestId = guest.GetProperty("Id").GetString() ?? guest.GetProperty("id").GetString();
        var future = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(2));
        (await _client.PostAsJsonAsync("/api/bookings", new
        {
            Year = future.Year,
            ClientId = guestId,
            RoomId = roomId,
            ArrivalDate = future.ToString("yyyy-MM-dd"),
            DepartureDate = future.AddDays(2).ToString("yyyy-MM-dd"),
            TariffId = tariffId,
            TariffTotalPrice = 300
        })).EnsureSuccessStatusCode();

        var analytics = await _client.GetFromJsonAsync<TariffAnalyticsDto>($"/api/tariffs/{tariffId}/analytics");
        Assert.NotNull(analytics);
        Assert.True(analytics!.SumContribution.TotalNetRevenue >= 0);
        Assert.Equal(24, analytics.FuturePlan.Count);
        Assert.NotNull(analytics.Coverage.Horizons);
        Assert.Equal(3, analytics.Coverage.Horizons.Count);
    }

    [Fact]
    public async Task Roll_forward_keeps_tariff_id_rejects_overlap_and_handles_leap_day()
    {
        var tariffId = await CreateTariffAsync("Seasonal", 90);
        var roomId = await CreateRoomAsync("Rleap");
        await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariffId, TargetType = "Room", TargetId = roomId });
        (await _client.PostAsJsonAsync("/api/tariff-seasons", new
        {
            TariffId = tariffId,
            Name = "Leap",
            StartDate = "2024-02-28",
            EndDate = "2024-02-29",
            AdjustmentType = "FixedOverride",
            Value = 110
        })).EnsureSuccessStatusCode();

        var rolled = await _client.PostAsJsonAsync($"/api/tariffs/{tariffId}/roll-forward", new TariffRollForwardRequest(1, 0, 10m, null, false));
        rolled.EnsureSuccessStatusCode();
        var result = await rolled.Content.ReadFromJsonAsync<TariffRollForwardResultDto>();
        Assert.Equal(tariffId, result!.TariffId);
        Assert.Equal(1, result.SeasonsAdded);

        var seasons = await _client.GetFromJsonAsync<List<JsonElement>>($"/api/tariff-seasons?tariffId={tariffId}");
        Assert.Contains(seasons!, s => (s.GetProperty("StartDate").GetString() ?? s.GetProperty("startDate").GetString()) == "2025-02-28");
        Assert.Contains(seasons!, s => (s.GetProperty("EndDate").GetString() ?? s.GetProperty("endDate").GetString()) == "2025-02-28");

        var assignments = await _client.GetFromJsonAsync<List<JsonElement>>($"/api/tariff-assignments?tariffId={tariffId}");
        Assert.Contains(assignments!, a => (a.GetProperty("TargetId").GetString() ?? a.GetProperty("targetId").GetString()) == roomId);

        var overlap = await _client.PostAsJsonAsync($"/api/tariffs/{tariffId}/roll-forward", new TariffRollForwardRequest(1, 0, null, 5m, false));
        Assert.Equal(HttpStatusCode.BadRequest, overlap.StatusCode);

        var coverage = await _client.GetFromJsonAsync<TariffCoverageDto>($"/api/tariffs/{tariffId}/coverage");
        Assert.Equal(3, coverage!.Horizons.Count);
        Assert.Contains(coverage.Horizons, h => h.Horizon == "370-night");
    }

    [Fact]
    public async Task Maintenance_nights_are_removed_from_available_room_nights()
    {
        var roomId = await CreateRoomAsync("Maint");
        var guestResponse = await _client.PostAsJsonAsync("/api/clients", new { LastName = "Works", FirstName = "Crew" });
        var guest = await guestResponse.Content.ReadFromJsonAsync<JsonElement>();
        var guestId = guest.GetProperty("Id").GetString() ?? guest.GetProperty("id").GetString();
        var year = DateTime.UtcNow.Year;
        (await _client.PostAsJsonAsync("/api/bookings", new
        {
            Year = year,
            ClientId = guestId,
            RoomId = roomId,
            ArrivalDate = $"{year}-03-01",
            DepartureDate = $"{year}-03-04",
            Status = "Maintenance"
        })).EnsureSuccessStatusCode();

        await _client.PostAsJsonAsync("/api/tariffs/cost-profiles", new TariffCostProfileDto(
            null, "Hotel default", "Hotel", null, null, "Default", null, null,
            5m, 0m, 0m, true, 365m, 0m, 100m, null, null));
        var tariffId = await CreateTariffAsync("MaintRate", 80);
        var preview = await _client.PostAsJsonAsync("/api/tariffs/contribution-preview", new TariffContributionPreviewRequest(tariffId, 80m, 1, 1, new DateOnly(year, 6, 1), roomId));
        preview.EnsureSuccessStatusCode();
        var body = await preview.Content.ReadFromJsonAsync<TariffContributionBreakdownDto>();
        Assert.True(body!.AllocatedFixedCosts > 0);
    }

    private async Task<string> CreateTariffAsync(string name, double price)
    {
        var response = await _client.PostAsJsonAsync("/api/tariffs", new
        {
            Name = name,
            ApplicabilityMode = "AnyDay",
            PricePerNight = price,
            Priority = 0,
            IsActive = true,
            TargetType = "Room"
        });
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        return created.GetProperty("Id").GetString() ?? created.GetProperty("id").GetString()!;
    }

    private async Task<string> CreateRoomAsync(string name)
    {
        var response = await _client.PostAsJsonAsync("/api/rooms", new { Name = name, Capacity = 2 });
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        return created.GetProperty("Id").GetString() ?? created.GetProperty("id").GetString()!;
    }
}

[Collection("Sequential")]
public class TariffContributionAuthApiTests
{
    private const string Issuer = "http://127.0.0.1:9/realms/HotelDruid";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("hoteldruid-test-signing-key-32b!"));

    [Fact]
    public async Task Clerk_can_use_standard_tariffs_but_not_financial_endpoints()
    {
        var root = Path.Combine(Path.GetTempPath(), $"api-tariff-auth-{Guid.NewGuid()}");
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

        var clerk = factory.CreateClient();
        clerk.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("desk-clerk"));
        (await clerk.GetAsync("/api/me")).EnsureSuccessStatusCode();
        var principals = await admin.GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        var clerkId = principals!.First(p => p.GetProperty("Subject").GetString() == "desk-clerk").GetProperty("Id").GetString();
        (await admin.PutAsJsonAsync($"/api/access/principals/{clerkId}/roles", new { roles = new[] { "clerk" } })).EnsureSuccessStatusCode();

        var tariffs = await clerk.GetAsync("/api/tariffs");
        Assert.Equal(HttpStatusCode.OK, tariffs.StatusCode);
        var relationships = await clerk.GetAsync("/api/tariffs/relationships");
        Assert.Equal(HttpStatusCode.OK, relationships.StatusCode);

        foreach (var path in new[]
        {
            "/api/tariffs/cost-profiles",
            "/api/tariffs/cost-overrides",
            "/api/tariffs/channel-commissions",
            "/api/tariffs/overview"
        })
        {
            var denied = await clerk.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        var preview = await clerk.PostAsJsonAsync("/api/tariffs/contribution-preview", new { Nights = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);

        var created = await clerk.PostAsJsonAsync("/api/tariffs", new { Name = "Clerk tariff", ApplicabilityMode = "AnyDay", PricePerNight = 70, IsActive = true, TargetType = "Room", Priority = 0 });
        created.EnsureSuccessStatusCode();
        var tariff = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = tariff.GetProperty("Id").GetString() ?? tariff.GetProperty("id").GetString();
        var clerkPolicy = await clerk.PutAsJsonAsync($"/api/tariffs/{id}", new
        {
            Id = id,
            Name = "Clerk tariff",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 70,
            IsActive = true,
            TargetType = "Room",
            Priority = 0,
            CancellationPolicy = new { FreeCancelDays = 1 }
        });
        Assert.Equal(HttpStatusCode.Forbidden, clerkPolicy.StatusCode);
        var adminPolicy = await admin.PutAsJsonAsync($"/api/tariffs/{id}", new
        {
            Id = id,
            Name = "Clerk tariff",
            ApplicabilityMode = "AnyDay",
            PricePerNight = 70,
            IsActive = true,
            TargetType = "Room",
            Priority = 0,
            CancellationPolicy = new { FreeCancelDays = 10 }
        });
        Assert.Equal(HttpStatusCode.OK, adminPolicy.StatusCode);
        var analytics = await clerk.GetAsync($"/api/tariffs/{id}/analytics");
        Assert.Equal(HttpStatusCode.Forbidden, analytics.StatusCode);
        var coverage = await clerk.GetAsync($"/api/tariffs/{id}/coverage");
        Assert.Equal(HttpStatusCode.OK, coverage.StatusCode);

        try { Directory.Delete(root, true); } catch { }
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
