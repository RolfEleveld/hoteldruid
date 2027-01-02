using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Mcp;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HotelDruid.Mcp.Tests;

[Collection("mcp")]
public sealed class McpCompactModeTests
{
    private const int CompactListBudgetBytes = 8 * 1024;
    private const int CompactListMaxTools = 15;

    [Fact]
    public async Task Compact_is_the_default_and_tools_list_stays_small()
    {
        await using var hotel = await StartAsync();
        await using var mcp = await ConnectAsync(hotel);

        var tools = await mcp.ListToolsAsync();
        var names = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var discovery in new[] { "list_areas", "search_actions", "describe_action", "call_action" })
            Assert.Contains(discovery, names);
        foreach (var desk in CompactMcp.DeskTools)
            Assert.Contains(desk, names);
        Assert.DoesNotContain(names, n => n.StartsWith("api_", StringComparison.Ordinal));

        Assert.True(tools.Count <= CompactListMaxTools, $"Compact tools/list has {tools.Count} tools.");
        var bytes = ListBytes(tools);
        Assert.True(bytes < CompactListBudgetBytes, $"Compact tools/list is {bytes} bytes.");

        // Full mode keeps listing every action.
        await using var full = await ConnectAsync(hotel, "mcp?mode=full");
        var fullTools = await full.ListToolsAsync();
        Assert.True(fullTools.Count > 300, $"Full tools/list has {fullTools.Count} tools.");
        Assert.DoesNotContain(fullTools, t => t.Name == "list_areas");
    }

    [Fact]
    public async Task Mode_comes_from_query_then_system_setting()
    {
        await using var hotel = await StartAsync();

        await SaveConfigAsync(hotel.Desk, full: true, pat: false, channels: false, fattura: false);
        await using (var bySetting = await ConnectAsync(hotel))
            Assert.Contains(await bySetting.ListToolsAsync(), t => t.Name == "api_get_rooms");
        await using (var queryWins = await ConnectAsync(hotel, "mcp?mode=compact"))
            Assert.DoesNotContain(await queryWins.ListToolsAsync(), t => t.Name == "api_get_rooms");

        await SaveConfigAsync(hotel.Desk, full: false, pat: false, channels: false, fattura: false);
        await using (var compactAgain = await ConnectAsync(hotel))
            Assert.Contains(await compactAgain.ListToolsAsync(), t => t.Name == "list_areas");
        await using (var fullByQuery = await ConnectAsync(hotel, "mcp?mode=full"))
            Assert.Contains(await fullByQuery.ListToolsAsync(), t => t.Name == "api_get_rooms");
    }

    [Fact]
    public async Task Every_endpoint_is_discoverable_and_callable_through_compact_mode()
    {
        await using var hotel = await StartAsync();
        var catalog = hotel.Factory.Services.GetRequiredService<EndpointMcpCatalog>();
        var audit = catalog.AuditEndpoints();
        Assert.DoesNotContain(audit, row => row.Category == "missing");

        // Disabled add-ons: absent from areas and search, refused by describe and call.
        await using (var compact = await ConnectAsync(hotel))
        {
            var areas = await CallJsonAsync(compact, "list_areas", new Dictionary<string, object?>());
            var areaIds = AreaIds(areas);
            Assert.Contains("bookings", areaIds);
            Assert.Contains("rooms", areaIds);
            Assert.Contains("guests", areaIds);
            Assert.Contains("tariffs", areaIds);
            Assert.Contains("billing", areaIds);
            Assert.Contains("ledger", areaIds);
            Assert.Contains("link", areaIds);
            Assert.Contains("access", areaIds);
            Assert.Contains("privacy", areaIds);
            Assert.Contains("maintenance", areaIds);
            Assert.Contains("events", areaIds);
            Assert.DoesNotContain("channels", areaIds);
            Assert.DoesNotContain("pat", areaIds);
            Assert.DoesNotContain("fatturapa", areaIds);
            Assert.DoesNotContain("compliance-it", areaIds);
            Assert.DoesNotContain("compliance-de", areaIds);
            Assert.DoesNotContain("compliance-es", areaIds);
            Assert.DoesNotContain("compliance-ch", areaIds);

            foreach (var hidden in new[] { "pat_list_tokens", "fatturapa_download", "list_channels", "api_get_channels_status" })
            {
                var described = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = hidden });
                Assert.True(described.IsError == true, hidden + " should be hidden: " + Text(described));
                var called = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = hidden });
                Assert.True(called.IsError == true, hidden + " should be refused: " + Text(called));
                Assert.Contains("disabled", Text(called), StringComparison.OrdinalIgnoreCase);
            }

            var hiddenItaly = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = "compliance_it_validate" });
            Assert.True(hiddenItaly.IsError == true, Text(hiddenItaly));
            var refusedItaly = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "compliance_it_validate" });
            Assert.True(refusedItaly.IsError == true, Text(refusedItaly));

            var hiddenGermany = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = "compliance_de_validate" });
            Assert.True(hiddenGermany.IsError == true, Text(hiddenGermany));
            var refusedGermany = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "compliance_de_validate" });
            Assert.True(refusedGermany.IsError == true, Text(refusedGermany));

            var hiddenSpain = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = "compliance_es_validate" });
            Assert.True(hiddenSpain.IsError == true, Text(hiddenSpain));
            var refusedSpain = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "compliance_es_validate" });
            Assert.True(refusedSpain.IsError == true, Text(refusedSpain));

            var hiddenSwitzerland = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = "compliance_ch_validate" });
            Assert.True(hiddenSwitzerland.IsError == true, Text(hiddenSwitzerland));
            var refusedSwitzerland = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "compliance_ch_validate" });
            Assert.True(refusedSwitzerland.IsError == true, Text(refusedSwitzerland));

            var hiddenAustria = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = "compliance_at_validate" });
            Assert.True(hiddenAustria.IsError == true, Text(hiddenAustria));
            var refusedAustria = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "compliance_at_validate" });
            Assert.True(refusedAustria.IsError == true, Text(refusedAustria));

            var hiddenUk = await compact.CallToolAsync("describe_action", new Dictionary<string, object?> { ["name"] = "compliance_gb_validate" });
            Assert.True(hiddenUk.IsError == true, Text(hiddenUk));
            var refusedUk = await compact.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "compliance_gb_validate" });
            Assert.True(refusedUk.IsError == true, Text(refusedUk));

            var disabledArea = await compact.CallToolAsync("search_actions", new Dictionary<string, object?> { ["area"] = "channels" });
            Assert.True(disabledArea.IsError == true, Text(disabledArea));
        }

        // Enable every add-on at runtime, same connection style, no restart.
        await SaveConfigAsync(hotel.Desk, full: false, pat: true, channels: true, fattura: true, italyCompliance: true);
        await using var mcp = await ConnectAsync(hotel);
        await using var fullClient = await ConnectAsync(hotel, "mcp?mode=full");
        var fullNames = (await fullClient.ListToolsAsync()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        var enabledAreas = AreaIds(await CallJsonAsync(mcp, "list_areas", new Dictionary<string, object?>()));
        Assert.Contains("channels", enabledAreas);
        Assert.Contains("pat", enabledAreas);
        Assert.Contains("fatturapa", enabledAreas);
        Assert.Contains("compliance-it", enabledAreas);

        // Collect every action compact mode can find through search_actions, area by area, page by page.
        var discovered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var area in enabledAreas)
        {
            var page = 1;
            while (true)
            {
                var result = await CallJsonAsync(mcp, "search_actions", new Dictionary<string, object?> { ["area"] = area, ["page"] = page });
                foreach (var row in result.GetProperty("actions").EnumerateArray())
                {
                    Assert.True(row.TryGetProperty("name", out _));
                    Assert.True(row.TryGetProperty("summary", out _));
                    Assert.False(row.TryGetProperty("inputSchema", out _), "search_actions must return name and one line only.");
                    discovered.Add(row.GetProperty("name").GetString()!);
                }
                if (page >= result.GetProperty("pages").GetInt32())
                    break;
                page++;
            }
        }

        var (dynamicTools, _, _) = await catalog.EvaluateAsync();
        var byRoute = dynamicTools.ToDictionary(
            t => $"{t.HttpMethod} {EndpointMcpCatalog.NormalizeRoute(t.RouteTemplate)}",
            t => t.Name,
            StringComparer.OrdinalIgnoreCase);

        // Calling every action can change settings (for example turn an add-on off), so keep the enabled
        // configuration and put it back whenever a call changed it.
        var enabledConfig = await hotel.Desk.GetStringAsync("/api/system/configuration");

        var checkedEndpoints = 0;
        foreach (var row in audit.Where(r => r.Category != "excluded"))
        {
            Assert.True(byRoute.TryGetValue($"{row.Method} {row.Route}", out var toolName), $"No MCP action for {row.Method} {row.Route}");
            Assert.Contains(toolName!, discovered);
            Assert.Contains(toolName!, fullNames);

            var described = await CallJsonAsync(mcp, "describe_action", new Dictionary<string, object?> { ["name"] = toolName });
            Assert.Equal(toolName, described.GetProperty("name").GetString());
            Assert.Equal(JsonValueKind.Object, described.GetProperty("inputSchema").ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(described.GetProperty("authorization").GetString()));

            // Callable: a call without arguments reaches the action (it may answer with a validation or not-found error,
            // but never with "unknown action" or "disabled").
            var called = await mcp.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = toolName, ["arguments"] = new Dictionary<string, object?>() });
            var text = Text(called);
            Assert.DoesNotContain("Unknown action", text);
            Assert.DoesNotContain("add-on is disabled", text);
            checkedEndpoints++;

            var current = await hotel.Desk.GetAsync("/api/system/configuration");
            if (!current.IsSuccessStatusCode || await current.Content.ReadAsStringAsync() != enabledConfig)
            {
                var restore = await hotel.Desk.PutAsync("/api/system/configuration", new StringContent(enabledConfig, Encoding.UTF8, "application/json"));
                Assert.True(restore.IsSuccessStatusCode, await restore.Content.ReadAsStringAsync());
            }
        }

        // Curated desk tools are actions too.
        foreach (var desk in CompactMcp.DeskTools)
        {
            Assert.Contains(desk, discovered);
            var described = await CallJsonAsync(mcp, "describe_action", new Dictionary<string, object?> { ["name"] = desk });
            Assert.Equal("desk", described.GetProperty("kind").GetString());
        }

        Assert.True(checkedEndpoints >= 340, $"Only {checkedEndpoints} endpoints checked.");
        Console.WriteLine($"compact parity: {checkedEndpoints} endpoints discoverable and callable; {discovered.Count} actions discovered");
    }

    [Fact]
    public async Task Call_action_runs_desk_and_api_actions_and_summarizes_by_default()
    {
        await using var hotel = await StartAsync();
        await using var mcp = await ConnectAsync(hotel);

        for (var i = 0; i < 14; i++)
        {
            (await hotel.Desk.PostAsJsonAsync("/api/rooms", new { Name = "CMP-" + (400 + i), Capacity = 2, HasBeds = "S" })).EnsureSuccessStatusCode();
        }

        // API action through call_action: summary pages the list and reports the count.
        var summary = await mcp.CallToolAsync("call_action", new Dictionary<string, object?>
        {
            ["name"] = "api_get_rooms",
            ["arguments"] = new Dictionary<string, object?>()
        });
        Assert.True(summary.IsError != true, Text(summary));
        var summaryJson = summary.StructuredContent!.Value;
        Assert.Equal(JsonValueKind.Array, summaryJson.ValueKind == JsonValueKind.Array ? JsonValueKind.Array : summaryJson.GetProperty("data").ValueKind);
        var summaryText = Text(summary);
        Assert.Contains("_total", summaryText);
        Assert.Contains("_summary", summaryText);

        var fullResult = await mcp.CallToolAsync("call_action", new Dictionary<string, object?>
        {
            ["name"] = "api_get_rooms",
            ["arguments"] = new Dictionary<string, object?>(),
            ["detail"] = "full"
        });
        Assert.True(fullResult.IsError != true, Text(fullResult));
        var fullText = Text(fullResult);
        Assert.DoesNotContain("_total", fullText);
        for (var i = 0; i < 14; i++)
            Assert.Contains("CMP-" + (400 + i), fullText);

        // Desk tool through call_action.
        var desk = await mcp.CallToolAsync("call_action", new Dictionary<string, object?>
        {
            ["name"] = "search_hotel",
            ["arguments"] = new Dictionary<string, object?> { ["query"] = "CMP-401" }
        });
        Assert.True(desk.IsError != true, Text(desk));
        Assert.Contains("CMP-401", Text(desk));

        // Write through call_action.
        var write = await mcp.CallToolAsync("call_action", new Dictionary<string, object?>
        {
            ["name"] = "api_post_rooms",
            ["arguments"] = new Dictionary<string, object?>
            {
                ["body"] = new Dictionary<string, object?> { ["name"] = "CMP-WRITE", ["capacity"] = 2, ["hasBeds"] = "S" }
            }
        });
        Assert.True(write.IsError != true, Text(write));
        Assert.Contains("CMP-WRITE", Text(write));

        var unknown = await mcp.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "no_such_action" });
        Assert.True(unknown.IsError == true);
        Assert.Contains("Unknown action", Text(unknown));
    }

    [Fact]
    public async Task Call_action_enforces_the_same_pat_scopes_as_the_endpoint()
    {
        await using var hotel = await StartAsync();
        await SaveConfigAsync(hotel.Desk, full: false, pat: true, channels: false, fattura: false);
        (await hotel.Desk.PostAsJsonAsync("/api/rooms", new { Name = "CMP-AUTH", Capacity = 2, HasBeds = "S" })).EnsureSuccessStatusCode();

        var created = await hotel.Desk.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "compact",
            scopes = new[] { "mcp:read", "rooms:read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var pat = doc.RootElement.TryGetProperty("Token", out var t) || doc.RootElement.TryGetProperty("token", out t) ? t.GetString()! : throw new InvalidOperationException(body);

        await using var mcp = await ConnectAsync(hotel, "mcp", pat);
        var read = await mcp.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "api_get_rooms", ["detail"] = "full" });
        Assert.True(read.IsError != true, Text(read));
        Assert.Contains("CMP-AUTH", Text(read));

        var write = await mcp.CallToolAsync("call_action", new Dictionary<string, object?>
        {
            ["name"] = "api_post_rooms",
            ["arguments"] = new Dictionary<string, object?> { ["body"] = new Dictionary<string, object?> { ["name"] = "CMP-DENIED", ["capacity"] = 2 } }
        });
        Assert.True(write.IsError == true, Text(write));
        Assert.Contains("403", Text(write));

        var billing = await mcp.CallToolAsync("call_action", new Dictionary<string, object?> { ["name"] = "api_get_billing_dunning_preview" });
        Assert.True(billing.IsError == true, Text(billing));
        Assert.Contains("403", Text(billing));
    }

    private static int ListBytes(IEnumerable<ModelContextProtocol.Client.McpClientTool> tools)
        => Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool).ToList(), ModelContextProtocol.McpJsonUtilities.DefaultOptions));

    private static HashSet<string> AreaIds(JsonElement areas)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in new[] { "core", "addOns" })
            foreach (var row in areas.GetProperty(group).EnumerateArray())
                ids.Add(row.GetProperty("area").GetString()!);
        return ids;
    }

    private static async Task<JsonElement> CallJsonAsync(McpClient mcp, string tool, Dictionary<string, object?> args)
    {
        var result = await mcp.CallToolAsync(tool, args);
        Assert.True(result.IsError != true, tool + ": " + Text(result));
        Assert.True(result.StructuredContent is { ValueKind: JsonValueKind.Object }, tool + " returned no structured content: " + Text(result));
        return result.StructuredContent!.Value.Clone();
    }

    private static string Text(CallToolResult result)
    {
        var text = string.Join("\n", result.Content.Select(block => block is TextContentBlock tb ? tb.Text : block.ToString()));
        if (result.StructuredContent is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } structured)
            text += "\n" + structured.GetRawText();
        return text;
    }

    private static async Task SaveConfigAsync(HttpClient desk, bool full, bool pat, bool channels, bool fattura, bool italyCompliance = false)
    {
        var cfg = new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2027,
            PersonalAccessTokensAllowed = pat,
            ChannelManagementAllowed = channels,
            McpToolListMode = full ? "full" : null,
            FatturaPa = fattura
                ? new FatturaPaSettingsDto(Enabled: true, PartitaIva: "IT01234567897", SdiRegistrationId: "ABC1234")
                : new FatturaPaSettingsDto(Enabled: false),
            CountryCode = italyCompliance ? "IT" : null,
            Compliance = italyCompliance
                ? new CountryComplianceSettingsDto
                {
                    Italy = new ItalyComplianceSettingsDto
                    {
                        Enabled = true,
                        Rt = new ItalyRtSettingsDto { Enabled = true, Brand = "simulator", Transport = "simulator" },
                        AlloggiatiWeb = new AlloggiatiWebSettingsDto
                        {
                            Enabled = true,
                            StructureCode = "MI-00123",
                            Username = "MI001234",
                            DryRunOnly = true
                        }
                    }
                }
                : null
        };
        var response = await desk.PutAsJsonAsync("/api/system/configuration", cfg);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<McpClient> ConnectAsync(IsolatedHotel hotel, string path = "mcp", string? bearerPat = null)
    {
        var toolHttp = hotel.Factory.CreateClient();
        var mcpHttp = hotel.Factory.CreateClient();
        if (!string.IsNullOrWhiteSpace(bearerPat))
            mcpHttp.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerPat);
        hotel.Factory.Services.GetRequiredService<HotelHttpSlot>().Override = toolHttp;
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(mcpHttp.BaseAddress!, path), Name = "hoteldruid-compact-test" },
            mcpHttp,
            LoggerFactory.Create(_ => { }),
            ownsHttpClient: false);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<IsolatedHotel> StartAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "hoteldruid-mcp-compact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousRoot = Environment.GetEnvironmentVariable("HOTELDRUID_DATAROOT");
        Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var desk = factory.CreateClient();
        (await desk.GetAsync("/api/status")).EnsureSuccessStatusCode();
        return new IsolatedHotel(root, previousRoot, factory, desk);
    }

    private sealed class IsolatedHotel(string root, string? previousRoot, WebApplicationFactory<Program> factory, HttpClient desk) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory => factory;
        public HttpClient Desk => desk;

        public async ValueTask DisposeAsync()
        {
            desk.Dispose();
            await factory.DisposeAsync();
            Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", previousRoot);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
