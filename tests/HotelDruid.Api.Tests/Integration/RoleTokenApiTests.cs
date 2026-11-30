using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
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
    public async Task Token_claim_opens_only_that_roles_folders(string role, string method, string path, bool allowed)
    {
        var response = await SendAsync([role], method, path);
        if (allowed)
            Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        else
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Two_claims_keep_each_folder()
    {
        var read = await SendAsync([DeskAccess.Reports, DeskAccess.Clerk], "GET", "/api/reports");
        var payment = await SendAsync([DeskAccess.Reports, DeskAccess.Clerk], "POST", "/api/money-history");
        var rooms = await SendAsync([DeskAccess.Reports], "GET", "/api/rooms");
        Assert.NotEqual(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, payment.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, rooms.StatusCode);
    }

    [Fact]
    public async Task Json_array_claim_is_read_as_several_roles()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenWithRawClaim("[\"clerk\",\"reports\"]"));
        var payment = await client.PostAsync("/api/money-history", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        var setup = await client.GetAsync("/api/system/configuration");
        Assert.NotEqual(HttpStatusCode.Forbidden, payment.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, setup.StatusCode);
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

        yield return Row(DeskAccess.Reports, "GET", "/api/money-history", true);
        yield return Row(DeskAccess.Reports, "GET", "/api/reports", true);
        yield return Row(DeskAccess.Reports, "GET", "/api/dispatch", true);
        yield return Row(DeskAccess.Reports, "POST", "/api/money-history", false);
        yield return Row(DeskAccess.Reports, "POST", "/api/dispatch", false);
        yield return Row(DeskAccess.Reports, "GET", "/api/bookings", false);

        yield return Row(DeskAccess.Messages, "GET", "/api/messages", true);
        yield return Row(DeskAccess.Messages, "POST", "/api/dispatch", true);
        yield return Row(DeskAccess.Messages, "GET", "/api/rooms", false);
        yield return Row(DeskAccess.Messages, "GET", "/api/bookings", false);

        yield return Row(DeskAccess.Administrator, "GET", "/api/users", true);
        yield return Row(DeskAccess.Administrator, "GET", "/api/warehouses", true);
        yield return Row(DeskAccess.Administrator, "PUT", "/api/system/ask", true);
    }

    private static object[] Row(string role, string method, string path, bool allowed) => [role, method, path, allowed];

    private async Task<HttpResponseMessage> SendAsync(string[] roles, string method, string path)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(roles));
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static string Token(IEnumerable<string> roles)
    {
        var claims = roles.Select(role => new Claim("hoteldruid_roles", role)).ToList();
        claims.Add(new Claim("preferred_username", "desk"));
        return Write(claims);
    }

    private static string TokenWithRawClaim(string raw)
        => Write([new Claim("hoteldruid_roles", raw), new Claim("preferred_username", "desk")]);

    private static string Write(IEnumerable<Claim> claims)
    {
        var token = new JwtSecurityToken(
            issuer: Issuer,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
