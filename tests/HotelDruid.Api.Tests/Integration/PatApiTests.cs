using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Pat;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class PatApiTests
{
    private const string Issuer = "http://127.0.0.1:9/realms/HotelDruid";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("hoteldruid-test-signing-key-32b!"));

    [Fact]
    public async Task Feature_off_refuses_a_pat_and_hides_nothing_from_status()
    {
        await using var host = await OpenHostAsync(allowed: false);
        var created = await host.Client.PostAsJsonAsync("/api/pat/tokens", NewToken("rooms:read"));
        Assert.Equal(HttpStatusCode.Conflict, created.StatusCode);

        var status = await host.Client.GetFromJsonAsync<JsonElement>("/api/pat/status");
        Assert.False(status.GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public async Task Basic_pat_reads_rooms_and_bearer_on_the_hotel_api_is_not_accepted()
    {
        await using var host = await OpenHostAsync(allowed: true);
        await host.Client.PostAsJsonAsync("/api/rooms", new { Name = "101", Capacity = 2 });
        var token = await CreateAsync(host.Client, "rooms:read");

        var basic = host.Anonymous();
        basic.DefaultRequestHeaders.Authorization = Basic(token);
        var rooms = await basic.GetAsync("/api/rooms");
        Assert.Equal(HttpStatusCode.OK, rooms.StatusCode);

        var bearer = host.Anonymous();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var acceptedAsOpenDesk = await bearer.GetAsync("/api/rooms");
        Assert.Equal(HttpStatusCode.OK, acceptedAsOpenDesk.StatusCode);

        await using var locked = await EnforcedHostAsync();
        await locked.AdminAsync();
        await SaveConfigAsync(locked.AdminClient(), allowed: true);
        var lockedToken = await CreateAsync(locked.AdminClient(), "rooms:read");
        var lockedBearer = locked.Anonymous();
        lockedBearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", lockedToken);
        var refused = await lockedBearer.GetAsync("/api/rooms");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Read_scope_cannot_write_and_write_scope_can()
    {
        await using var host = await OpenHostAsync(allowed: true);
        var read = await CreateAsync(host.Client, "rooms:read");
        var write = await CreateAsync(host.Client, "rooms:write");

        var reader = host.Anonymous();
        reader.DefaultRequestHeaders.Authorization = Basic(read);
        var denied = await reader.PostAsJsonAsync("/api/rooms", new { Name = "201", Capacity = 2 });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var writer = host.Anonymous();
        writer.DefaultRequestHeaders.Authorization = Basic(write);
        var saved = await writer.PostAsJsonAsync("/api/rooms", new { Name = "202", Capacity = 2 });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Revoked_and_expired_tokens_fail_on_the_next_request()
    {
        await using var host = await OpenHostAsync(allowed: true);
        var token = await CreateAsync(host.Client, "rooms:read");
        var list = await host.Client.GetFromJsonAsync<List<PatPublic>>("/api/pat/tokens");
        var id = list!.Single(row => row.Name == "desk").Id;

        var revoked = await host.Client.DeleteAsync($"/api/pat/tokens/{id}");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        var client = host.Anonymous();
        client.DefaultRequestHeaders.Authorization = Basic(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/rooms")).StatusCode);

        var second = await CreateAsync(host.Client, "rooms:read", "later");
        var again = await host.Client.GetFromJsonAsync<List<PatPublic>>("/api/pat/tokens");
        var later = again!.Single(row => row.Name == "later");
        var store = host.Factory.Services.GetRequiredService<PatFileStore>();
        var record = await store.GetAsync(later.Id);
        record!.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await store.SaveAsync(record);

        var expired = host.Anonymous();
        expired.DefaultRequestHeaders.Authorization = Basic(second);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/api/rooms")).StatusCode);
    }

    [Fact]
    public async Task Turning_the_feature_off_refuses_an_existing_pat()
    {
        await using var host = await OpenHostAsync(allowed: true);
        var token = await CreateAsync(host.Client, "rooms:read");
        await SaveConfigAsync(host.Client, allowed: false);

        var client = host.Anonymous();
        client.DefaultRequestHeaders.Authorization = Basic(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/rooms")).StatusCode);
    }

    [Fact]
    public async Task Reduced_roles_expire_only_tokens_that_no_longer_fit_and_removed_users_lose_every_token()
    {
        await using var host = await EnforcedHostAsync();
        await host.AdminAsync();
        await host.AssignAsync("desk-clerk", [DeskAccess.Clerk]);
        await SaveConfigAsync(host.AdminClient(), allowed: true);

        var clerk = host.ClientFor("desk-clerk");
        var bookings = await CreateAsync(clerk, "bookings:read", "stays");
        var reports = await CreateAsync(clerk, "reports:read", "sheets");

        await host.AssignAsync("desk-clerk", [DeskAccess.Reports]);

        var stayCall = host.Anonymous();
        stayCall.DefaultRequestHeaders.Authorization = Basic(bookings);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stayCall.GetAsync("/api/bookings")).StatusCode);

        var reportCall = host.Anonymous();
        reportCall.DefaultRequestHeaders.Authorization = Basic(reports);
        var reportsRead = await reportCall.GetAsync("/api/reports/desk/arrivals");
        Assert.NotEqual(HttpStatusCode.Unauthorized, reportsRead.StatusCode);

        var listed = await clerk.GetFromJsonAsync<List<PatPublic>>("/api/pat/tokens");
        var expired = listed!.Single(row => row.Name == "stays");
        Assert.True(expired.Expired);

        await host.AssignAsync("desk-clerk", [DeskAccess.Clerk, DeskAccess.Reports]);
        var changed = await clerk.PutAsJsonAsync($"/api/pat/tokens/{expired.Id}", new
        {
            name = "stays",
            scopes = new[] { "bookings:read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30)
        });
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());

        var tooMuch = await clerk.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "admin-only",
            scopes = new[] { "access:write" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(10)
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooMuch.StatusCode);

        var principals = await host.AdminClient().GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
        var id = principals!.First(row => row.GetProperty("Subject").GetString() == "desk-clerk").GetProperty("Id").GetString();

        var one = await host.AdminClient().DeleteAsync($"/api/pat/tokens/{expired.Id}");
        Assert.Equal(HttpStatusCode.NotFound, one.StatusCode);

        var revokeAll = await host.AdminClient().PostAsync($"/api/access/principals/{id}/tokens/revoke-all", null);
        Assert.True(revokeAll.IsSuccessStatusCode, await revokeAll.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await reportCall.GetAsync("/api/reports/desk/arrivals")).StatusCode);

        var leftover = await CreateAsync(clerk, "reports:read", "after-revoke");
        await host.AssignAsync("desk-clerk", []);
        var removed = await host.AdminClient().DeleteAsync($"/api/access/principals/{id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var leftoverCall = host.Anonymous();
        leftoverCall.DefaultRequestHeaders.Authorization = Basic(leftover);
        Assert.Equal(HttpStatusCode.Unauthorized, (await leftoverCall.GetAsync("/api/reports/desk/arrivals")).StatusCode);

        var stored = Directory.GetFiles(Path.Combine(host.Root, "collections", "personal_access_tokens"), "*.json")
            .Where(path => !Path.GetFileName(path).StartsWith('_'))
            .Select(path => JsonSerializer.Deserialize<PatRecord>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }))
            .Where(row => row is not null && row.Name == "after-revoke")
            .ToList();
        Assert.Single(stored);
        Assert.True(stored[0]!.ExpiresAt <= DateTimeOffset.UtcNow);
        Assert.Equal("user-removed", stored[0]!.ExpiredReason);
    }

    [Fact]
    public async Task Stored_token_file_does_not_contain_the_secret_or_require_the_account_in_the_token()
    {
        await using var host = await OpenHostAsync(allowed: true);
        var token = await CreateAsync(host.Client, "rooms:read");
        Assert.DoesNotContain("local", token, StringComparison.OrdinalIgnoreCase);
        var files = Directory.GetFiles(Path.Combine(host.Root, "collections", "personal_access_tokens"), "*.json")
            .Where(path => !Path.GetFileName(path).StartsWith('_'));
        Assert.NotEmpty(files);
        foreach (var file in files)
            Assert.DoesNotContain(token, File.ReadAllText(file));
    }

    private static object NewToken(params string[] scopes) => new
    {
        name = "desk",
        scopes,
        expiresAt = DateTimeOffset.UtcNow.AddDays(30)
    };

    private static async Task<string> CreateAsync(HttpClient client, string scope, string name = "desk")
    {
        var response = await client.PostAsJsonAsync("/api/pat/tokens", new
        {
            name,
            scopes = new[] { scope },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30)
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return ReadToken(doc.RootElement);
    }

    private static string ReadToken(JsonElement root)
    {
        if (root.TryGetProperty("Token", out var pascal) || root.TryGetProperty("token", out pascal))
            return pascal.GetString()!;
        throw new InvalidOperationException("The create response did not include the token: " + root);
    }

    private static AuthenticationHeaderValue Basic(string pat)
        => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));

    private static async Task SaveConfigAsync(HttpClient client, bool allowed)
    {
        SystemConfiguration? existing = null;
        var current = await client.GetAsync("/api/system/configuration");
        if (current.IsSuccessStatusCode)
            existing = await current.Content.ReadFromJsonAsync<SystemConfiguration>();
        existing ??= new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 };
        existing.PersonalAccessTokensAllowed = allowed;
        var saved = await client.PutAsJsonAsync("/api/system/configuration", existing);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    private static async Task<OpenPatHost> OpenHostAsync(bool allowed)
    {
        var root = Path.Combine(Path.GetTempPath(), "api-pat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var host = new OpenPatHost(factory, root);
        await SaveConfigAsync(host.Client, allowed);
        return host;
    }

    private static Task<EnforcedPatHost> EnforcedHostAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "api-pat-auth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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
        return Task.FromResult(new EnforcedPatHost(factory, root));
    }

    private sealed class OpenPatHost(WebApplicationFactory<Program> factory, string root) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public string Root { get; } = root;
        public HttpClient Client { get; } = factory.CreateClient();
        public HttpClient Anonymous() => Factory.CreateClient();

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            Factory.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EnforcedPatHost : IAsyncDisposable
    {
        public EnforcedPatHost(WebApplicationFactory<Program> factory, string root)
        {
            Factory = factory;
            Root = root;
            Client = factory.CreateClient();
        }

        public WebApplicationFactory<Program> Factory { get; }
        public string Root { get; }
        public HttpClient Client { get; }
        public HttpClient Anonymous() => Factory.CreateClient();
        public HttpClient AdminClient() => ClientFor("hotel-admin");

        public async Task AdminAsync()
            => (await AdminClient().GetAsync("/api/me")).EnsureSuccessStatusCode();

        public HttpClient ClientFor(string subject)
        {
            var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt(subject));
            return client;
        }

        public async Task AssignAsync(string subject, string[] roles)
        {
            await ClientFor(subject).GetAsync("/api/me");
            var list = await AdminClient().GetFromJsonAsync<List<JsonElement>>("/api/access/principals");
            var id = list!.First(row => row.GetProperty("Subject").GetString() == subject).GetProperty("Id").GetString();
            (await AdminClient().PutAsJsonAsync($"/api/access/principals/{id}/roles", new { roles })).EnsureSuccessStatusCode();
        }

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            Factory.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private static string Jwt(string subject)
    {
        var token = new JwtSecurityToken(
            issuer: Issuer,
            claims: [new Claim("sub", subject), new Claim("preferred_username", subject), new Claim("iss", Issuer)],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
