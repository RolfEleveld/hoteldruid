using System.Net.Http.Headers;
using System.Net.Http.Json;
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
public sealed class McpParityTests
{
    [Fact]
    public async Task Every_api_endpoint_is_covered_by_mcp_or_explicitly_excluded_and_unique()
    {
        await using var hotel = await StartAsync();
        var catalog = hotel.Factory.Services.GetRequiredService<EndpointMcpCatalog>();

        // 1. Audit every RouteEndpoint in ASP.NET Core EndpointDataSource
        var audit = catalog.AuditEndpoints();
        Assert.NotEmpty(audit);

        var missing = audit.Where(row => row.Category == "missing").ToList();
        Assert.True(missing.Count == 0,
            "Endpoints missing MCP coverage:\n" + string.Join("\n", missing.Select(m => $"  {m.Method} {m.Route}")));

        // Every excluded route must be one of the explicitly documented infrastructure routes
        var excluded = audit.Where(row => row.Category == "excluded").ToList();
        foreach (var ex in excluded)
        {
            Assert.True(EndpointMcpExclusions.IsInfrastructureExcluded(ex.Route),
                $"Unexpected excluded route: {ex.Method} {ex.Route}");
        }

        // 2. Enable all add-ons and verify 100% of add-on endpoints are covered in tools/list with unique names
        await SaveConfigAsync(hotel.Desk, patAllowed: true, channelsAllowed: true, fatturaPaEnabled: true, italyComplianceEnabled: true);
        await using var mcp = await ConnectMcpAsync(hotel);
        var tools = await mcp.ListToolsAsync();

        var names = tools.Select(t => t.Name).ToList();
        var duplicates = names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(duplicates.Count == 0, "Duplicate MCP tool names: " + string.Join(", ", duplicates));

        // Every core derived tool and add-on route tool must appear
        var nameSet = names.ToHashSet(StringComparer.Ordinal);
        foreach (var core in catalog.CoreTools)
            Assert.Contains(core.Name, nameSet);

        // Verify every add-on-owned endpoint in AuditEndpoints() is covered by an enabled contributor's McpToolDefinition
        var (allDynamicTools, _, _) = await catalog.EvaluateAsync();
        var coveredRoutes = allDynamicTools
            .Select(t => $"{t.HttpMethod} {EndpointMcpCatalog.NormalizeRoute(t.RouteTemplate)}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var uncoveredAddOnEndpoints = audit
            .Where(row => row.Category == "addon" && !coveredRoutes.Contains($"{row.Method} {row.Route}"))
            .ToList();
        Assert.True(uncoveredAddOnEndpoints.Count == 0,
            "Add-on endpoints missing MCP tool coverage:\n" + string.Join("\n", uncoveredAddOnEndpoints.Select(m => $"  [{m.ToolOrReason}] {m.Method} {m.Route}")));

        // Verify all 8 PAT tools, FatturaPA tools, and all Channels endpoints appear
        Assert.Contains("pat_get_status", nameSet);
        Assert.Contains("pat_list_tokens", nameSet);
        Assert.Contains("pat_list_scopes", nameSet);
        Assert.Contains("pat_create_token", nameSet);
        Assert.Contains("pat_update_token", nameSet);
        Assert.Contains("pat_revoke_token", nameSet);
        Assert.Contains("pat_revoke_all_tokens", nameSet);
        Assert.Contains("pat_revoke_principal_tokens", nameSet);
        Assert.Contains("fatturapa_download", nameSet);
        Assert.Contains("compliance_it_validate", nameSet);
        Assert.Contains("compliance_it_generate", nameSet);
        Assert.Contains("compliance_it_list_documents", nameSet);
        Assert.Contains("compliance_it_download_document", nameSet);
        Assert.Contains("compliance_it_run_due", nameSet);
        Assert.Contains("fatturapa_transmit_dry_run", nameSet);
        Assert.Contains("list_channels", nameSet);
        Assert.Contains("api_get_channels_status", nameSet);
        Assert.Contains("api_get_channels_components", nameSet);

        // Every tool must have a non-empty description and an object input schema
        foreach (var tool in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), $"Tool '{tool.Name}' has empty description.");
            Assert.Equal(JsonValueKind.Object, tool.JsonSchema.ValueKind);
        }
    }

    [Fact]
    public async Task Derived_core_tools_execute_read_write_route_and_query_endpoints_end_to_end()
    {
        await using var hotel = await StartAsync();
        await using var mcp = await ConnectMcpAsync(hotel);

        // POST /api/rooms via derived tool
        var created = await mcp.CallToolAsync("api_post_rooms", new Dictionary<string, object?>
        {
            ["body"] = new Dictionary<string, object?>
            {
                ["name"] = "MCP-301",
                ["capacity"] = 2,
                ["hasBeds"] = "S"
            }
        });
        Assert.True(created.IsError != true, ExtractText(created));
        Assert.Contains("MCP-301", ExtractText(created));

        // GET /api/rooms via derived tool
        var rooms = await mcp.CallToolAsync("api_get_rooms", new Dictionary<string, object?>());
        Assert.True(rooms.IsError != true, ExtractText(rooms));
        Assert.Contains("MCP-301", ExtractText(rooms));

        // GET /api/billing/dunning/preview via derived tool (query parameter)
        var dunning = await mcp.CallToolAsync("api_get_billing_dunning_preview", new Dictionary<string, object?>
        {
            ["asOf"] = "2026-12-31"
        });
        Assert.True(dunning.IsError != true, ExtractText(dunning));

        // GET /api/tariffs/overview via derived tool
        var overview = await mcp.CallToolAsync("api_get_tariffs_overview", new Dictionary<string, object?>());
        Assert.True(overview.IsError != true, ExtractText(overview));

        // GET /api/reports/calendar-html/buildings via derived tool
        var buildings = await mcp.CallToolAsync("api_get_reports_calendar_html_buildings", new Dictionary<string, object?>());
        Assert.True(buildings.IsError != true, ExtractText(buildings));
    }

    [Fact]
    public async Task Derived_tools_enforce_same_pat_scopes_and_authorization_as_http_endpoints()
    {
        await using var hotel = await StartAsync();
        await SaveConfigAsync(hotel.Desk, patAllowed: true, channelsAllowed: false, fatturaPaEnabled: false);
        (await hotel.Desk.PostAsJsonAsync("/api/rooms", new { Name = "AUTH-101", Capacity = 2, HasBeds = "S" })).EnsureSuccessStatusCode();

        // Read-only rooms PAT: can call api_get_rooms, CANNOT call api_post_rooms or billing tools
        var pat = await CreatePatAsync(hotel.Desk, ["mcp:read", "rooms:read"]);
        await using var mcp = await ConnectMcpAsync(hotel, pat);

        var okRead = await mcp.CallToolAsync("api_get_rooms", new Dictionary<string, object?>());
        Assert.True(okRead.IsError != true, ExtractText(okRead));
        Assert.Contains("AUTH-101", ExtractText(okRead));

        var deniedWrite = await mcp.CallToolAsync("api_post_rooms", new Dictionary<string, object?>
        {
            ["body"] = new Dictionary<string, object?> { ["name"] = "DENIED-1", ["capacity"] = 2, ["hasBeds"] = "S" }
        });
        Assert.True(deniedWrite.IsError == true, "Expected write with read-only PAT to fail: " + ExtractText(deniedWrite));
        Assert.Contains("403", ExtractText(deniedWrite));

        var deniedBilling = await mcp.CallToolAsync("api_get_billing_dunning_preview", new Dictionary<string, object?>());
        Assert.True(deniedBilling.IsError == true, "Expected billing call without billing scope to fail: " + ExtractText(deniedBilling));
        Assert.Contains("403", ExtractText(deniedBilling));
    }

    [Fact]
    public async Task Addon_tools_appear_and_disappear_at_runtime_without_restart()
    {
        await using var hotel = await StartAsync();
        await using var mcp = await ConnectMcpAsync(hotel);

        // 1. Initially all add-ons are disabled -> zero PAT, Channels, or FatturaPA tools
        var initialNames = (await mcp.ListToolsAsync()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(initialNames, n => n.StartsWith("fatturapa_", StringComparison.Ordinal));
        Assert.DoesNotContain(initialNames, n => n.StartsWith("compliance_it_", StringComparison.Ordinal));
        Assert.DoesNotContain(initialNames, n => n.StartsWith("pat_", StringComparison.Ordinal));
        Assert.DoesNotContain(initialNames, n => n.Contains("_channels", StringComparison.Ordinal));
        Assert.DoesNotContain("list_channels", initialNames);
        Assert.DoesNotContain("read_channel", initialNames);

        // Calling a disabled curated channel tool over MCP must be refused
        var refusedChannel = await mcp.CallToolAsync("list_channels", new Dictionary<string, object?>());
        Assert.True(refusedChannel.IsError == true);
        Assert.Contains("disabled", ExtractText(refusedChannel), StringComparison.OrdinalIgnoreCase);

        // Core desk inbox/messages remain available while channels add-on is off
        Assert.Contains("list_inbox", initialNames);
        Assert.Contains("list_messages", initialNames);

        // BillingAddOnLoader returns zero MCP contributors for disabled config
        var loader = hotel.Factory.Services.GetRequiredService<BillingAddOnLoader>();
        Assert.Empty(loader.GetMcpContributors(new SystemConfiguration()));

        // 2. Enable PAT at runtime (no restart) -> PAT tools appear immediately; Channels & FatturaPA stay absent
        await SaveConfigAsync(hotel.Desk, patAllowed: true, channelsAllowed: false, fatturaPaEnabled: false);
        var patNames = (await mcp.ListToolsAsync()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("pat_get_status", patNames);
        Assert.Contains("pat_list_tokens", patNames);
        Assert.DoesNotContain("list_channels", patNames);
        Assert.DoesNotContain("fatturapa_download", patNames);

        var patStatus = await mcp.CallToolAsync("pat_get_status", new Dictionary<string, object?>());
        Assert.True(patStatus.IsError != true, ExtractText(patStatus));
        Assert.Contains("\"allowed\":true", ExtractText(patStatus), StringComparison.OrdinalIgnoreCase);

        // 3. Enable Channels at runtime (no restart) -> Channels curated + derived tools appear immediately
        await SaveConfigAsync(hotel.Desk, patAllowed: true, channelsAllowed: true, fatturaPaEnabled: false);
        var chanNames = (await mcp.ListToolsAsync()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("list_channels", chanNames);
        Assert.Contains("api_get_channels_status", chanNames);
        Assert.DoesNotContain("fatturapa_download", chanNames);

        var chanStatus = await mcp.CallToolAsync("api_get_channels_status", new Dictionary<string, object?>());
        Assert.True(chanStatus.IsError != true, ExtractText(chanStatus));

        // 4. Enable FatturaPA with valid Italian registration at runtime (no restart) -> FatturaPA tools appear
        await SaveConfigAsync(hotel.Desk, patAllowed: true, channelsAllowed: true, fatturaPaEnabled: true);
        var allNames = (await mcp.ListToolsAsync()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("fatturapa_download", allNames);
        Assert.Contains("fatturapa_transmit_dry_run", allNames);

        // 5. Disable all add-ons again at runtime (no restart) -> all add-on tools vanish immediately
        await SaveConfigAsync(hotel.Desk, patAllowed: false, channelsAllowed: false, fatturaPaEnabled: false);
        var afterDisable = (await mcp.ListToolsAsync()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(afterDisable, n => n.StartsWith("fatturapa_", StringComparison.Ordinal));
        Assert.DoesNotContain(afterDisable, n => n.StartsWith("pat_", StringComparison.Ordinal));
        Assert.DoesNotContain(afterDisable, n => n.Contains("_channels", StringComparison.Ordinal));
        Assert.DoesNotContain("list_channels", afterDisable);
    }

    private static async Task<string> CreatePatAsync(HttpClient desk, string[] scopes)
    {
        var res = await desk.PostAsJsonAsync("/api/pat/tokens", new
        {
            name = "parity-test",
            scopes,
            expiresAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("Token", out var t) || doc.RootElement.TryGetProperty("token", out t)
            ? t.GetString()!
            : throw new InvalidOperationException(body);
    }

    private static async Task SaveConfigAsync(HttpClient desk, bool patAllowed, bool channelsAllowed, bool fatturaPaEnabled, bool italyComplianceEnabled = false)
    {
        var cfg = new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2027,
            PersonalAccessTokensAllowed = patAllowed,
            ChannelManagementAllowed = channelsAllowed,
            FatturaPa = fatturaPaEnabled
                ? new FatturaPaSettingsDto(
                    Enabled: true,
                    PartitaIva: "IT01234567897",
                    SdiRegistrationId: "ABC1234")
                : new FatturaPaSettingsDto(Enabled: false),
            CountryCode = italyComplianceEnabled ? "IT" : null,
            Compliance = italyComplianceEnabled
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

    private static async Task<McpClient> ConnectMcpAsync(IsolatedHotel hotel, string? bearerPat = null)
    {
        var toolHttp = hotel.Factory.CreateClient();
        var mcpHttp = hotel.Factory.CreateClient();
        if (!string.IsNullOrWhiteSpace(bearerPat))
            mcpHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerPat);
        hotel.Factory.Services.GetRequiredService<HotelHttpSlot>().Override = toolHttp;

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(mcpHttp.BaseAddress!, "mcp?mode=full"),
                Name = "hoteldruid-parity-test"
            },
            mcpHttp,
            LoggerFactory.Create(_ => { }),
            ownsHttpClient: false);
        return await McpClient.CreateAsync(transport);
    }

    private static string ExtractText(CallToolResult result)
        => result.StructuredContent is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } structured
            ? structured.GetRawText()
            : string.Join("\n", result.Content.Select(block => block is TextContentBlock tb ? tb.Text : block.ToString()));

    private static async Task<IsolatedHotel> StartAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "hoteldruid-mcp-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousRoot = Environment.GetEnvironmentVariable("HOTELDRUID_DATAROOT");
        Environment.SetEnvironmentVariable("HOTELDRUID_DATAROOT", root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var desk = factory.CreateClient();
        var status = await desk.GetAsync("/api/status");
        status.EnsureSuccessStatusCode();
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
