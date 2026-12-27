using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class AccessControlApiTests
{
    private const string Issuer = "http://127.0.0.1:9/realms/HotelDruid";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("hoteldruid-test-signing-key-32b!"));

    [Fact]
    public async Task Open_desk_returns_administrator_from_me()
    {
        await using var host = await StartAsync(enforced: false);
        var me = await host.Client.GetFromJsonAsync<MeProfile>("/api/me");
        Assert.NotNull(me);
        Assert.False(me!.Enforced);
        Assert.Contains(DeskAccess.Administrator, me.Roles);
        Assert.True(me.IsAdministrator);
    }

    [Fact]
    public async Task Pending_caller_is_forbidden_recorded_and_listed_first()
    {
        await using var host = await StartAsync(admins: "hotel-admin");
        await host.AdminAsync();
        var pending = host.ClientFor("new.clerk");
        var denied = await pending.GetAsync("/api/bookings");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var me = await pending.GetFromJsonAsync<MeProfile>("/api/me");
        Assert.True(me!.Pending);
        Assert.Empty(me.Roles);

        var list = await host.AdminClient().GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        Assert.NotNull(list);
        Assert.Equal("new.clerk", list![0].GetProperty("Username").GetString());
        Assert.Equal("Pending", list[0].GetProperty("Status").GetString());
        Assert.Contains("/api/bookings", list[0].GetProperty("LastDeniedPath").GetString());
    }

    [Fact]
    public async Task Environment_admin_is_administrator_and_cannot_lose_the_role()
    {
        await using var host = await StartAsync(admins: "hotel-admin");
        var me = await host.AdminClient().GetFromJsonAsync<MeProfile>("/api/me");
        Assert.True(me!.IsAdministrator);
        Assert.Equal("env", me.BootstrapSource);

        var list = await host.AdminClient().GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        var id = list!.First(row => row.GetProperty("Username").GetString() == "hotel-admin").GetProperty("Id").GetString();
        var refused = await host.AdminClient().PutAsJsonAsync($"/api/access/principals/{id}/roles", new { roles = new[] { "clerk" } });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    [Fact]
    public async Task First_person_becomes_administrator_once_and_the_marker_survives_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"api-first-user-{Guid.NewGuid()}");
        Directory.CreateDirectory(root);
        try
        {
            await using (var host = await StartAsync(root: root, admins: null, disposeRoot: false))
            {
                var first = host.ClientFor("first.person");
                var rooms = await first.GetAsync("/api/rooms");
                Assert.NotEqual(HttpStatusCode.Forbidden, rooms.StatusCode);
                var me = await first.GetFromJsonAsync<MeProfile>("/api/me");
                Assert.True(me!.IsAdministrator);
                Assert.Equal("first-user", me.BootstrapSource);
                Assert.True(File.Exists(Path.Combine(root, "collections", "access_principals", "_bootstrap.json")));

                var second = host.ClientFor("second.person");
                var denied = await second.GetAsync("/api/rooms");
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }

            await using (var restarted = await StartAsync(root: root, admins: null, disposeRoot: false))
            {
                var again = restarted.ClientFor("third.person");
                var denied = await again.GetAsync("/api/rooms");
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Two_first_callers_do_not_both_become_administrator()
    {
        await using var host = await StartAsync(admins: null);
        var one = host.ClientFor("racer-a");
        var two = host.ClientFor("racer-b");
        var results = await Task.WhenAll(one.GetAsync("/api/rooms"), two.GetAsync("/api/rooms"));
        var allowed = results.Count(response => response.StatusCode != HttpStatusCode.Forbidden);
        Assert.Equal(1, allowed);
    }

    [Fact]
    public async Task Service_account_does_not_take_the_first_user_grant()
    {
        await using var host = await StartAsync(admins: null);
        var service = host.ClientFor("service-account-hoteldruid-messages", clientId: "HotelDruid-messages");
        var denied = await service.GetAsync("/api/dispatch");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var me = await service.GetFromJsonAsync<MeProfile>("/api/me");
        Assert.Equal("service", me!.Kind);
        Assert.False(me.IsAdministrator);

        var person = host.ClientFor("desk.clerk");
        var rooms = await person.GetAsync("/api/rooms");
        Assert.NotEqual(HttpStatusCode.Forbidden, rooms.StatusCode);
    }

    [Fact]
    public async Task Last_administrator_cannot_be_removed_unless_environment_admins_exist()
    {
        await using var host = await StartAsync(admins: null);
        var first = host.ClientFor("only.admin");
        await first.GetAsync("/api/me");
        var list = await first.GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        var id = list!.First().GetProperty("Id").GetString();
        var refused = await first.PutAsJsonAsync($"/api/access/principals/{id}/roles", new { roles = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    [Fact]
    public async Task Room_service_can_change_condition_and_cannot_rewrite_the_room()
    {
        await using var host = await StartAsync(admins: "hotel-admin");
        await host.AdminAsync();
        var created = await host.AdminClient().PostAsJsonAsync("/api/rooms", new { Name = "HK-1", Capacity = 2 });
        created.EnsureSuccessStatusCode();
        var room = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = room.GetProperty("Id").GetString();

        await host.AssignAsync("housekeep", [DeskAccess.RoomService]);
        var house = host.ClientFor("housekeep");
        var condition = await house.PutAsJsonAsync($"/api/rooms/{id}/condition", new { condition = "dirty" });
        Assert.Equal(HttpStatusCode.OK, condition.StatusCode);
        var rewrite = await house.PutAsJsonAsync($"/api/rooms/{id}", new { Name = "HK-1", Capacity = 3 });
        Assert.Equal(HttpStatusCode.Forbidden, rewrite.StatusCode);
        var booking = await house.PostAsJsonAsync("/api/bookings", new { });
        Assert.Equal(HttpStatusCode.Forbidden, booking.StatusCode);
    }

    [Fact]
    public async Task Windows_localhost_principal_is_stored_under_windows_local()
    {
        var identity = CallerIdentityReader.Read(WindowsPrincipal("HOTEL\\anna"));
        Assert.NotNull(identity);
        Assert.Equal(CallerIdentityReader.WindowsIssuer, identity!.Issuer);
        Assert.Equal("HOTEL\\anna", identity.Username);

        await using var host = await StartAsync(windows: true, admins: "HOTEL\\anna");
        var client = host.Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Windows-User", "HOTEL\\anna");
        var response = await client.GetAsync("/api/me");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        var me = JsonSerializer.Deserialize<MeProfile>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal(CallerIdentityReader.WindowsIssuer, me!.Issuer);
        Assert.True(me.IsAdministrator);
    }

    [Fact]
    public async Task Identity_admins_match_verified_email_and_IDENTITY_ADMINS()
    {
        var previous = Environment.GetEnvironmentVariable("IDENTITY_ADMINS");
        Environment.SetEnvironmentVariable("IDENTITY_ADMINS", "email:boss@hotel.test");
        try
        {
            await using var host = await StartAsync(admins: null, useEnvironmentAdmins: true);
            var client = host.ClientFor("boss", email: "boss@hotel.test", emailVerified: true);
            var me = await client.GetFromJsonAsync<MeProfile>("/api/me");
            Assert.True(me!.IsAdministrator);
            Assert.Equal("env", me.BootstrapSource);
        }
        finally
        {
            Environment.SetEnvironmentVariable("IDENTITY_ADMINS", previous);
        }
    }

    private static ClaimsPrincipal WindowsPrincipal(string name)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.PrimarySid, "S-1-5-21-1"),
            new Claim("preferred_username", name)
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Negotiate", ClaimTypes.Name, ClaimTypes.Role));
    }

    private static async Task<TestHost> StartAsync(
        bool enforced = true,
        string? admins = "hotel-admin",
        string? root = null,
        bool windows = false,
        bool useEnvironmentAdmins = false,
        bool disposeRoot = true)
    {
        root ??= Path.Combine(Path.GetTempPath(), $"api-access-{Guid.NewGuid()}");
        Directory.CreateDirectory(root);
        if (!useEnvironmentAdmins)
            Environment.SetEnvironmentVariable("IDENTITY_ADMINS", null);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", root);
            if (windows)
            {
                builder.UseSetting("Identity:Provider", "windows");
                builder.UseSetting("Identity:WindowsHandler", "test");
            }
            else if (enforced)
            {
                builder.UseSetting("Identity:Provider", "keycloak");
                builder.UseSetting("Identity:Issuer", Issuer);
            }

            if (!useEnvironmentAdmins && !string.IsNullOrWhiteSpace(admins))
                builder.UseSetting("Identity:Admins", admins);

            builder.ConfigureTestServices(services =>
            {
                if (windows)
                {
                    services.AddAuthentication("TestWindows")
                        .AddScheme<AuthenticationSchemeOptions, TestWindowsHandler>("TestWindows", _ => { });
                    services.PostConfigure<AuthenticationOptions>(options =>
                    {
                        options.DefaultScheme = "TestWindows";
                        options.DefaultAuthenticateScheme = "TestWindows";
                        options.DefaultChallengeScheme = "TestWindows";
                    });
                }
                else if (enforced)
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
                }
            });
        });

        return new TestHost(factory, root, disposeRoot);
    }

    private sealed class TestHost : IAsyncDisposable
    {
        public TestHost(WebApplicationFactory<Program> factory, string root, bool disposeRoot)
        {
            Factory = factory;
            Root = root;
            DisposeRoot = disposeRoot;
            Client = factory.CreateClient();
        }

        public WebApplicationFactory<Program> Factory { get; }
        public string Root { get; }
        public bool DisposeRoot { get; }
        public HttpClient Client { get; }

        public HttpClient AdminClient() => ClientFor("hotel-admin");

        public async Task AdminAsync()
        {
            var response = await AdminClient().GetAsync("/api/me");
            response.EnsureSuccessStatusCode();
        }

        public HttpClient ClientFor(string subject, string? clientId = null, string? email = null, bool emailVerified = false)
        {
            var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, clientId, email, emailVerified));
            return client;
        }

        public async Task AssignAsync(string subject, string[] roles)
        {
            await ClientFor(subject).GetAsync("/api/me");
            var list = await AdminClient().GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
            var id = list!.First(row => row.GetProperty("Subject").GetString() == subject).GetProperty("Id").GetString();
            var saved = await AdminClient().PutAsJsonAsync($"/api/access/principals/{id}/roles", new { roles });
            saved.EnsureSuccessStatusCode();
        }

        public async ValueTask DisposeAsync()
        {
            Factory.Dispose();
            if (DisposeRoot && Directory.Exists(Root))
            {
                try { Directory.Delete(Root, recursive: true); } catch { }
            }
            await Task.CompletedTask;
        }
    }

    private static string Token(string subject, string? clientId, string? email, bool emailVerified)
    {
        var claims = new List<Claim>
        {
            new("sub", subject),
            new("preferred_username", subject),
            new("iss", Issuer)
        };
        if (!string.IsNullOrWhiteSpace(clientId))
            claims.Add(new Claim("azp", clientId));
        if (!string.IsNullOrWhiteSpace(email))
        {
            claims.Add(new Claim("email", email));
            claims.Add(new Claim("email_verified", emailVerified ? "true" : "false"));
        }
        var token = new JwtSecurityToken(
            issuer: Issuer,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class TestWindowsHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public TestWindowsHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            System.Text.Encodings.Web.UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Windows-User", out var name) || string.IsNullOrWhiteSpace(name))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, name.ToString()),
                new Claim(ClaimTypes.PrimarySid, "S-1-5-21-" + name.ToString().GetHashCode()),
                new Claim("preferred_username", name.ToString()),
                new Claim("iss", CallerIdentityReader.WindowsIssuer)
            };
            var identity = new ClaimsIdentity(claims, "Negotiate", ClaimTypes.Name, ClaimTypes.Role);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "TestWindows")));
        }
    }
}
