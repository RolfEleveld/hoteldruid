using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelDruid.Mcp;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace HotelDruid.Mcp.Tests;

[Collection("mcp")]
public sealed class PatMcpTests
{
    [Fact]
    public async Task Mcp_accepts_bearer_pat_and_passes_it_on_as_basic()
    {
        await using var hotel = await StartAsync();
        var desk = hotel.Factory.CreateClient();
        await SaveConfigAsync(desk, allowed: true);
        (await desk.PostAsJsonAsync("/api/rooms", new { Name = "911", Capacity = 2, HasBeds = "S" })).EnsureSuccessStatusCode();

        var created = await desk.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "agent",
            scopes = new[] { "mcp:read", "rooms:read", "bookings:read", "tariffs:read", "system:read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var pat = ReadToken(doc.RootElement);

        var toolHttp = hotel.Factory.CreateClient();
        var mcpHttp = hotel.Factory.CreateClient();
        mcpHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pat);
        hotel.Factory.Services.GetRequiredService<HotelHttpSlot>().Override = toolHttp;

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(mcpHttp.BaseAddress!, "mcp"),
                Name = "hoteldruid-pat"
            },
            mcpHttp,
            LoggerFactory.Create(_ => { }),
            ownsHttpClient: false);
        await using var mcp = await McpClient.CreateAsync(transport);
        var rooms = await mcp.CallToolAsync("find_availability", new Dictionary<string, object?>
        {
            ["arrival"] = "2027-03-16",
            ["departure"] = "2027-03-18",
            ["guests"] = 2
        });
        Assert.False(rooms.IsError ?? false, rooms.ToString());

        var basicOnly = hotel.Factory.CreateClient();
        basicOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));
        var refused = await basicOnly.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Mcp_pat_without_rooms_scope_cannot_read_rooms_on_the_callback()
    {
        await using var hotel = await StartAsync();
        var desk = hotel.Factory.CreateClient();
        await SaveConfigAsync(desk, allowed: true);
        (await desk.PostAsJsonAsync("/api/rooms", new { Name = "912", Capacity = 2, HasBeds = "S" })).EnsureSuccessStatusCode();

        var created = await desk.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "mcp-only",
            scopes = new[] { "mcp:read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var pat = ReadToken(doc.RootElement);

        var toolHttp = hotel.Factory.CreateClient();
        var mcpHttp = hotel.Factory.CreateClient();
        mcpHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pat);
        hotel.Factory.Services.GetRequiredService<HotelHttpSlot>().Override = toolHttp;

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(mcpHttp.BaseAddress!, "mcp"),
                Name = "hoteldruid-pat-scope"
            },
            mcpHttp,
            LoggerFactory.Create(_ => { }),
            ownsHttpClient: false);
        await using var mcp = await McpClient.CreateAsync(transport);
        var rooms = await mcp.CallToolAsync("find_availability", new Dictionary<string, object?>
        {
            ["arrival"] = "2027-03-16",
            ["departure"] = "2027-03-18",
            ["guests"] = 2
        });
        var text = rooms.StructuredContent is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } structured
            ? structured.GetRawText()
            : string.Join('\n', rooms.Content.Select(block => block.ToString()));
        Assert.True(rooms.StructuredContent is { ValueKind: JsonValueKind.Object }, text);
        var reply = rooms.StructuredContent!.Value;
        var ok = (reply.TryGetProperty("ok", out var okNode) || reply.TryGetProperty("Ok", out okNode))
            && okNode.ValueKind is JsonValueKind.True or JsonValueKind.False
            && okNode.GetBoolean();
        Assert.False(ok, text);
        Assert.True(
            (reply.TryGetProperty("data", out var data) || reply.TryGetProperty("Data", out data))
            && data.ValueKind == JsonValueKind.Object
            && (data.TryGetProperty("status", out var statusNode) || data.TryGetProperty("Status", out statusNode))
            && statusNode.TryGetInt32(out var status)
            && status == 403,
            text);
        Assert.DoesNotContain("912", text);
    }

    private static async Task<IsolatedHotel> StartAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "hoteldruid-mcp-pat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previous = Environment.GetEnvironmentVariable("HOTELDRUID_DATAROOT");
        Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        _ = factory.CreateClient();
        return new IsolatedHotel(factory, root, previous);
    }

    private static string ReadToken(JsonElement root)
    {
        if (root.TryGetProperty("Token", out var value) || root.TryGetProperty("token", out value))
            return value.GetString()!;
        throw new InvalidOperationException("The create response did not include the token: " + root);
    }

    private static async Task SaveConfigAsync(HttpClient client, bool allowed)
    {
        var existing = new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027, PersonalAccessTokensAllowed = allowed };
        var saved = await client.PutAsJsonAsync("/api/system/configuration", existing);
        saved.EnsureSuccessStatusCode();
    }

    private sealed class IsolatedHotel(WebApplicationFactory<Program> factory, string root, string? previousRoot) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;

        public ValueTask DisposeAsync()
        {
            Factory.Dispose();
            Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", previousRoot);
            try { Directory.Delete(root, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }
}
