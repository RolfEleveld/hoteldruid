using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class RoleTokenApiTests : IAsyncLifetime
{
    private const string Issuer = "http://127.0.0.1:9/realms/HotelDruid";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("hoteldruid-test-signing-key-32b!"));

    private WebApplicationFactory<Program> _factory = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-role-token-{Guid.NewGuid()}");
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("DataRoot", _root);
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
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    }

    [Theory]
    [MemberData(nameof(RoleCalls))]
    public async Task Assigned_role_opens_only_that_roles_folders(string role, string method, string path, bool allowed)
    {
        await EnsureAdminAsync();
        await AssignAsync(role, [role]);
        var response = await SendAsync(role, method, path);
        if (allowed)
            Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        else
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Two_roles_keep_each_folder()
    {
        await EnsureAdminAsync();
        await AssignAsync("reports-clerk", [DeskAccess.Reports, DeskAccess.Clerk]);
        await AssignAsync("reports-only", [DeskAccess.Reports]);
        var read = await SendAsync("reports-clerk", "GET", "/api/reports");
        var payment = await SendAsync("reports-clerk", "POST", "/api/money-history");
        var rooms = await SendAsync("reports-only", "GET", "/api/rooms");
        Assert.NotEqual(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, payment.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, rooms.StatusCode);
    }

    [Fact]
    public async Task Token_hoteldruid_roles_are_ignored()
    {
        await EnsureAdminAsync();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("token-role-user", ["clerk"]));
        var payment = await client.PostAsync("/api/money-history", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, payment.StatusCode);
    }

    public static IEnumerable<object[]> RoleCalls()
    {
        yield return Row(DeskAccess.Clerk, "GET", "/api/bookings", true);
        yield return Row(DeskAccess.Clerk, "GET", "/api/booking-guests", true);
        yield return Row(DeskAccess.Clerk, "GET", "/api/clients", true);
        yield return Row(DeskAccess.Clerk, "GET", "/api/money-history", true);
        yield return Row(DeskAccess.Clerk, "POST", "/api/money-history", true);
        yield return Row(DeskAccess.Clerk, "GET", "/api/dispatch", true);
        yield return Row(DeskAccess.Clerk, "POST", "/api/system/ask/query", true);
        yield return Row(DeskAccess.Clerk, "PUT", "/api/system/ask", false);
        yield return Row(DeskAccess.Clerk, "GET", "/api/warehouses", false);

        yield return Row(DeskAccess.RoomService, "GET", "/api/bookings", true);
        yield return Row(DeskAccess.RoomService, "GET", "/api/stay-groups", true);
        yield return Row(DeskAccess.RoomService, "GET", "/api/guest-files?date=2026-12-01", true);
        yield return Row(DeskAccess.RoomService, "GET", "/api/inventory", true);
        yield return Row(DeskAccess.RoomService, "GET", "/api/clients", false);
        yield return Row(DeskAccess.RoomService, "GET", "/api/warehouses", false);
        yield return Row(DeskAccess.RoomService, "GET", "/api/tariffs", false);
        yield return Row(DeskAccess.RoomService, "POST", "/api/money-history", false);
        yield return Row(DeskAccess.RoomService, "POST", "/api/bookings", false);

        yield return Row(DeskAccess.Reports, "GET", "/api/money-history", true);
        yield return Row(DeskAccess.Reports, "GET", "/api/reports", true);
        yield return Row(DeskAccess.Reports, "GET", "/api/dispatch", true);
        yield return Row(DeskAccess.Reports, "POST", "/api/money-history", false);
        yield return Row(DeskAccess.Reports, "POST", "/api/dispatch", false);
        yield return Row(DeskAccess.Reports, "GET", "/api/bookings", false);

        yield return Row(DeskAccess.Messages, "GET", "/api/dispatch", true);
        yield return Row(DeskAccess.Messages, "POST", "/api/dispatch", true);
        yield return Row(DeskAccess.Messages, "GET", "/api/messages", false);
        yield return Row(DeskAccess.Messages, "GET", "/api/rooms", false);
        yield return Row(DeskAccess.Messages, "GET", "/api/bookings", false);

        yield return Row(DeskAccess.Administrator, "GET", "/api/users", true);
        yield return Row(DeskAccess.Administrator, "GET", "/api/warehouses", true);
        yield return Row(DeskAccess.Administrator, "PUT", "/api/system/ask", true);
    }

    private static object[] Row(string role, string method, string path, bool allowed) => [role, method, path, allowed];

    private async Task EnsureAdminAsync()
    {
        var client = AdminClient();
        var me = await client.GetAsync("/api/me");
        me.EnsureSuccessStatusCode();
    }

    private async Task AssignAsync(string subject, string[] roles)
    {
        var caller = _factory.CreateClient();
        caller.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, roles));
        await caller.GetAsync("/api/me");

        var admin = AdminClient();
        var list = await admin.GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        var id = list!.First(row => row.GetProperty("Subject").GetString() == subject).GetProperty("Id").GetString();
        var saved = await admin.PutAsJsonAsync($"/api/access/principals/{id}/roles", new { roles });
        saved.EnsureSuccessStatusCode();
    }

    private HttpClient AdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("hotel-admin", []));
        return client;
    }

    private async Task<HttpResponseMessage> SendAsync(string subject, string method, string path)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, []));
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static string Token(string subject, IEnumerable<string> tokenRoles)
    {
        var claims = new List<Claim>
        {
            new("sub", subject),
            new("preferred_username", subject),
            new("iss", Issuer)
        };
        foreach (var role in tokenRoles)
            claims.Add(new Claim("hoteldruid_roles", role));
        var token = new JwtSecurityToken(
            issuer: Issuer,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
