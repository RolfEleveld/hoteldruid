using System.Net;
using HotelDruid.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class DeskAccessApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _open = null!;
    private WebApplicationFactory<Program> _keycloak = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), $"api-desk-access-{Guid.NewGuid()}");
        Directory.CreateDirectory(_root);
        _open = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _keycloak = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("DataRoot", _root);
                builder.UseSetting("Identity:Provider", "keycloak");
                builder.UseSetting("Identity:Issuer", "http://127.0.0.1:9/realms/HotelDruid");
            });
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _open.Dispose();
        _keycloak.Dispose();
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Absent_provider_allows_the_api()
    {
        var response = await _open.CreateClient().GetAsync("/api/rooms");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Keycloak_refuses_an_api_call_without_a_token()
    {
        var client = _keycloak.CreateClient();
        var rooms = await client.GetAsync("/api/rooms");
        var health = await client.GetAsync("/health");
        var front = await client.GetAsync("/api/system/identity-front");
        Assert.Equal(HttpStatusCode.Unauthorized, rooms.StatusCode);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, front.StatusCode);
    }
}
