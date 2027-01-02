using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotelDruid.Api.Services;
using HotelDruid.Mcp;
using HotelDruid.Manager;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class ItalyRtDryRunTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Brands = ["simulator", "epson", "custom", "rch", "ditron", "olivetti"];
    private static readonly DateTime Now = new(2027, 5, 3, 14, 0, 0, DateTimeKind.Utc);
    private const string Password = "dry-run-test-password";

    private sealed class FixedClock : IBillingClock { public DateTime UtcNow => Now; }

    private readonly List<(string Url, string Body)> _sent = [];
    private readonly List<(string Type, Dictionary<string, object?> Payload)> _events = [];
    private readonly List<string> _relayCommands = [];
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private HttpClient _device = null!;
    private string _root = "";
    private string _brand = "epson";
    private string? _mcpSession;
    private int _counter;
    private ConfigWrapper _config = null!;
    private string? _pat;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();
        _device?.Dispose();
        if (_root.Length > 0)
        {
            try { Directory.Delete(_root, true); } catch { }
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }

    private sealed class Publisher(List<(string Type, Dictionary<string, object?> Payload)> events) : IEventPublisher
    {
        public Task<EventPublishResult> PublishAsync(string eventType, string source, string? entityType = null, string? entityId = null,
            Dictionary<string, object?>? payload = null, string? actor = null, string? correlationId = null, CancellationToken cancellationToken = default)
        {
            var data = payload ?? [];
            lock (events) events.Add((eventType, data));
            return Task.FromResult(new EventPublishResult(
                new IntegrationEventDto(Guid.NewGuid().ToString("N"), eventType, source, "outbound", Now, entityType, entityId, correlationId, actor, data), []));
        }
    }

    private sealed class ConfigWrapper(ISystemConfigurationStore inner) : ISystemConfigurationStore
    {
        public string? Raw { get; set; }
        public int? FailOnReadAfter { get; set; }

        public Task<SystemConfiguration?> GetAsync()
        {
            if (FailOnReadAfter is int remaining)
            {
                if (remaining == 0)
                {
                    FailOnReadAfter = null;
                    throw new IOException("Configuration could not be read.");
                }
                FailOnReadAfter = remaining - 1;
            }
            return Raw is not null
                ? Task.FromResult(JsonSerializer.Deserialize<SystemConfiguration>(Raw, Json))
                : inner.GetAsync();
        }
        public Task SaveAsync(SystemConfiguration config) => inner.SaveAsync(config);
        public Task DeleteAsync() => inner.DeleteAsync();
    }

    private void Start()
    {
        _root = Path.Combine(Path.GetTempPath(), "hd-it-rt-dry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _device = new HttpClient(new Handler(async (req, ct) =>
        {
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            _sent.Add((req.RequestUri!.ToString(), body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(DeviceResponse(), Encoding.UTF8, "application/xml") };
        }));
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock, FixedClock>();
                services.RemoveAll<ISystemConfigurationStore>();
                services.AddSingleton<ISystemConfigurationStore>(sp =>
                    _config = new ConfigWrapper(new SystemConfigurationStore(sp.GetRequiredService<IKeyValueStore>())));
                services.RemoveAll<ItalyRtService>();
                services.AddSingleton(sp => new ItalyRtService(
                    sp.GetRequiredService<CountryComplianceLoader>(),
                    sp.GetRequiredService<ISystemConfigurationStore>(),
                    sp.GetRequiredService<IKeyValueStore>(),
                    sp.GetRequiredService<ComplianceTaxRateService>(),
                    sp.GetRequiredService<IBillingClock>(),
                    _root,
                    new Publisher(_events),
                    _device));
            });
        });
        _client = _factory.CreateClient();
        _factory.Services.GetRequiredService<HotelHttpSlot>().Override = _client;
        _factory.Services.GetRequiredService<ISystemConfigurationStore>();
    }

    private string DeviceResponse() => _brand == "rch"
        ? "<Service><res>OK</res><err>0</err><docNum>0042</docNum><zNum>0015</zNum></Service>"
        : """<response success="true" code="0" status="OK"><addInfo><fiscalReceiptNumber>0042</fiscalReceiptNumber><zRepNumber>0015</zRepNumber><fiscalReceiptDate>03/05/2027</fiscalReceiptDate><fiscalDoc>0042</fiscalDoc><nClose>0015</nClose><date>03052027</date><printerStatus>OK</printerStatus></addInfo></response>""";

    private static SystemConfiguration Config(string brand, string transport)
    {
        var sim = brand == "simulator";
        return new SystemConfiguration
        {
            CountryCode = "IT",
            PersonalAccessTokensAllowed = true,
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Rt = new ItalyRtSettingsDto
                    {
                        Enabled = true,
                        Brand = brand,
                        Model = sim ? null : "Test model",
                        Transport = sim ? "simulator" : transport,
                        Host = sim ? null : "192.168.1.50",
                        Port = sim ? null : 80,
                        DeviceMatricola = sim ? null : "99RT9876543",
                        OperatorCode = "1",
                        AuthUsername = brand == "custom" ? "admin" : null,
                        DepartmentMappings = [new ItalyRtDepartmentMappingDto { VatCategoryCode = "accommodation", DepartmentNumber = 1 }],
                        PaymentMappings = [new ItalyRtPaymentMappingDto { PaymentMethod = "cash", TenderCategory = "cash", DevicePaymentType = "0", DevicePaymentIndex = "0", Label = "CONTANTI" }]
                    }
                }
            }
        };
    }

    private async Task ConfigureAsync(string brand, string transport, bool? dryRun)
    {
        _brand = brand;
        _config.Raw = null;
        var config = Config(brand, transport);
        if (dryRun is bool value)
            config.Compliance!.Italy!.Rt!.DryRunOnly = value;
        await _config.SaveAsync(config);
    }

    private async Task ConfigureRawAsync(string brand, string transport, string? rawValue)
    {
        _brand = brand;
        var config = Config(brand, transport);
        await _config.SaveAsync(config);
        var node = JsonSerializer.SerializeToNode(config, Json)!;
        var rt = node["compliance"]!["italy"]!["rt"]!.AsObject();
        if (rawValue is null)
            rt.Remove("dryRunOnly");
        else
            rt["dryRunOnly"] = JsonNode.Parse(rawValue);
        _config.Raw = node.ToJsonString();
    }

    private sealed record Outcome(bool Success, RtActionResponse? Result, string Text);

    private static Outcome ParseHttp(bool success, string text)
        => new(success, success ? JsonSerializer.Deserialize<RtActionResponse>(text, Json) : null, text);

    private async Task<Outcome> InvokeAsync(string path, string operation)
    {
        var id = (++_counter).ToString();
        var sale = new RtSaleRequest($"pay-{id}", $"bk-{id}", null, null, "cash", 120m, DateOnly.FromDateTime(Now));
        var annul = new RtAnnulmentRequest($"ref-{id}", null, "0007", "0021", DateOnly.FromDateTime(Now), "99RT9876543",
            operation == "refund" ? "refund" : "annulment", $"bk-{id}", "cash", 120m);
        var z = new RtZReportRequest(DateOnly.FromDateTime(Now));
        var service = _factory.Services.GetRequiredService<ItalyRtService>();

        if (path is "direct" or "relay")
        {
            try
            {
                var result = operation switch
                {
                    "sale" => await service.IssueReceiptAsync(sale),
                    "annulment" or "refund" => await service.IssueAnnulmentAsync(annul),
                    "z-report" => await service.RunZReportAsync(z),
                    "test-print" => await service.TestPrintAsync(),
                    "status" => await service.ProbeStatusAsync(),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation))
                };
                return new Outcome(result is not null, result, JsonSerializer.Serialize(result, Json));
            }
            catch (Exception ex) when (ex is ComplianceValidationException or InvalidOperationException)
            {
                return new Outcome(false, null, ex.Message);
            }
        }

        if (path == "cli")
        {
            Assert.Equal("z-report", operation);
            using var http = new HttpClient(new Handler(async (req, ct) =>
            {
                var clone = new HttpRequestMessage(req.Method, req.RequestUri!.PathAndQuery);
                clone.Content = new StringContent(await req.Content!.ReadAsStringAsync(ct), Encoding.UTF8, "application/json");
                clone.Headers.Authorization = req.Headers.Authorization;
                return await _client.SendAsync(clone, ct);
            }));
            try
            {
                if (_pat is null)
                {
                    using var created = await _client.PostAsJsonAsync("/api/pat/tokens", new
                    {
                        name = "rt-dry-run-test",
                        scopes = new[] { "compliance:read", "compliance:write" },
                        expiresAt = DateTimeOffset.UtcNow.AddDays(7)
                    });
                    var createdText = await created.Content.ReadAsStringAsync();
                    Assert.True(created.IsSuccessStatusCode, createdText);
                    using var doc = JsonDocument.Parse(createdText);
                    _pat = doc.RootElement.EnumerateObject().Single(p => p.Name.Equals("token", StringComparison.OrdinalIgnoreCase)).Value.GetString();
                }
                var text = await ComplianceRunCli.RunRtZReportAsync(http, "http://hotel.local", _pat!, "2027-05-03");
                return ParseHttp(true, text);
            }
            catch (InvalidOperationException ex)
            {
                return new Outcome(false, null, ex.Message);
            }
        }

        object? body = operation switch
        {
            "sale" => sale,
            "annulment" or "refund" => annul,
            "z-report" => z,
            _ => null
        };

        if (path == "mcp")
            return await InvokeMcpAsync(operation switch
            {
                "sale" => "compliance_it_rt_issue_receipt",
                "annulment" or "refund" => "compliance_it_rt_annul_receipt",
                "z-report" => "compliance_it_rt_z_report",
                "test-print" => "compliance_it_rt_test_print",
                "status" => "compliance_it_rt_probe",
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            }, body);

        var route = operation switch
        {
            "sale" => "receipts",
            "annulment" or "refund" => "annulments",
            "z-report" => "z-report",
            "test-print" => "test-print",
            "status" => "probe",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        using var response = body is null
            ? await _client.PostAsync($"/api/compliance/it/rt/{route}", null)
            : await _client.PostAsync($"/api/compliance/it/rt/{route}", JsonContent.Create(body, body.GetType(), options: Json));
        return ParseHttp(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<JsonElement?> McpRequestAsync(string method, object? parameters, bool notification = false)
    {
        var payload = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method };
        if (!notification) payload["id"] = ++_counter;
        if (parameters is not null) payload["params"] = parameters;
        using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp?mode=full")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        if (_mcpSession is not null)
            req.Headers.Add("Mcp-Session-Id", _mcpSession);
        using var resp = await _client.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.IsSuccessStatusCode, text);
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var sessions))
            _mcpSession = sessions.First();
        if (notification)
            return null;
        if (resp.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            foreach (var line in text.Split('\n'))
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                using var item = JsonDocument.Parse(line[5..].Trim());
                if (item.RootElement.TryGetProperty("result", out _) || item.RootElement.TryGetProperty("error", out _))
                    return item.RootElement.Clone();
            }
            throw new InvalidOperationException("MCP returned no result: " + text);
        }
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private async Task<Outcome> InvokeMcpAsync(string tool, object? body)
    {
        if (_mcpSession is null && !_mcpInitialized)
        {
            await McpRequestAsync("initialize", new
            {
                protocolVersion = "2025-03-26",
                capabilities = new Dictionary<string, object>(),
                clientInfo = new { name = "rt-dry-run-test", version = "1.0" }
            });
            await McpRequestAsync("notifications/initialized", null, notification: true);
            _mcpInitialized = true;
        }
        var arguments = new Dictionary<string, object?>();
        if (body is not null)
            arguments["body"] = JsonSerializer.SerializeToElement(body, body.GetType(), Json);
        var response = (await McpRequestAsync("tools/call", new { name = tool, arguments }))!.Value;
        if (response.TryGetProperty("error", out var error))
            return new Outcome(false, null, error.GetRawText());
        var result = response.GetProperty("result");
        var text = result.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object
            ? structured.GetRawText()
            : string.Join("\n", result.GetProperty("content").EnumerateArray()
                .Where(c => c.TryGetProperty("text", out _)).Select(c => c.GetProperty("text").GetString()));
        var failed = result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True;
        return ParseHttp(!failed, text);
    }
    private bool _mcpInitialized;

    public static IEnumerable<object[]> Cases()
    {
        foreach (var brand in Brands)
        foreach (var path in new[] { "direct", "relay", "cli", "mcp", "api" })
            yield return [brand, path];
    }

    private static string[] Transports(string path) => path switch
    {
        "direct" => ["direct-http"],
        "relay" => ["browser-relay"],
        _ => ["direct-http", "browser-relay"]
    };

    private static bool Supported(string brand, string transport, string operation)
    {
        if (brand == "simulator") return true;
        if (brand is "ditron" or "olivetti") return false;
        if (transport == "browser-relay" && brand is not ("epson" or "custom")) return false;
        if (brand == "rch" && operation is "refund" or "annulment") return false;
        return true;
    }

    private string[] PendingRelays()
    {
        var dir = Path.Combine(_root, "compliance", "IT", "rt", "relays");
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : [];
    }

    private async Task AssertDryRunAsync(string path, string brand, string transport, string operation)
    {
        var beforeEvents = _events.Count;
        var outcome = await InvokeAsync(path, operation);
        Assert.Empty(_sent);
        Assert.Null(outcome.Result?.Relay);
        if (outcome.Result?.Relay is { } relay)
            _relayCommands.Add(relay.Body);
        Assert.Empty(_relayCommands);
        Assert.Empty(PendingRelays());

        if (!Supported(brand, transport, operation))
        {
            Assert.False(outcome.Success, outcome.Text);
            return;
        }

        Assert.True(outcome.Success, outcome.Text);
        var result = outcome.Result!;
        var events = _events.Skip(beforeEvents).ToList();

        if (operation == "test-print" && brand == "simulator")
        {
            Assert.Equal("simulator", result.Mode);
            Assert.True(result.DeviceStatus!.IsSimulated);
            return;
        }

        Assert.True(result.IsDryRun, outcome.Text);
        if (brand != "simulator")
        {
            Assert.Equal("dry-run", result.Mode);
            Assert.NotNull(result.DryRunPreview);
            Assert.Contains("DRY RUN", result.DryRunPreview!.Label);
            Assert.Equal(brand, result.DryRunPreview.Brand);
            Assert.False(string.IsNullOrWhiteSpace(result.DryRunPreview.Body));
        }
        else
        {
            Assert.Equal("simulator", result.Mode);
        }

        var ev = Assert.Single(events);
        Assert.Equal(true, ev.Payload["isDryRun"]);
        Assert.Equal(true, ev.Payload["isSimulated"]);
        if (brand != "simulator")
        {
            Assert.Equal("compliance.it.rt.dry_run_simulated", ev.Type);
            Assert.Equal(false, ev.Payload["transmitted"]);
        }

        if (result.Receipt is { } receipt)
        {
            var stored = await _client.GetFromJsonAsync<RtReceiptRecord>(
                $"/api/compliance/it/rt/receipts/by-payment/{receipt.PaymentJournalId}", Json);
            Assert.NotNull(stored);
            Assert.True(stored!.IsDryRun);
            Assert.True(stored.IsSimulated);
            Assert.Equal(receipt.ReceiptId, stored.ReceiptId);
            Assert.Equal(result.DryRunPreview, stored.DryRunPreview);
        }
        if (result.ZReport is { } z)
        {
            Assert.True(z.IsDryRun);
            var status = await _client.GetFromJsonAsync<RtStatusSummaryDto>("/api/compliance/it/rt/status", Json);
            Assert.True(status!.LastZReport!.IsDryRun);
        }
        Assert.DoesNotContain(Password, outcome.Text);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + Password)), outcome.Text);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Dry_run_prevents_fiscal_commands_for_every_brand_and_path(string brand, string path)
    {
        Start();
        await ConfigureAsync(brand, Transports(path)[0], dryRun: true);
        if (brand == "custom")
            Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync("/api/compliance/it/rt/credentials", new RtCredentialsUpdateRequest(Password))).StatusCode);

        string[] operations = path == "cli" ? ["z-report"] : ["sale", "annulment", "refund", "z-report", "test-print"];
        foreach (var transport in Transports(path))
        {
            await ConfigureAsync(brand, transport, dryRun: true);
            foreach (var operation in operations)
                await AssertDryRunAsync(path, brand, transport, operation);
        }
        Assert.Empty(_sent);
        Assert.Empty(PendingRelays());
    }

    private async Task<Outcome> CompleteIfRelayAsync(Outcome outcome, string transport, string brand)
    {
        if (transport == "browser-relay" && brand != "simulator")
        {
            Assert.Equal("browser-relay", outcome.Result!.Mode);
            var relay = Assert.IsType<RtBrowserRelayChallenge>(outcome.Result.Relay);
            Assert.Empty(_sent);
            _relayCommands.Add(relay.Body);
            // Emulate the desk browser forwarding the relay command to the fake device.
            using var request = new HttpRequestMessage(new HttpMethod(relay.HttpMethod), relay.TargetUrl)
            {
                Content = new StringContent(relay.Body, Encoding.UTF8, "application/xml")
            };
            using var deviceResponse = await _device.SendAsync(request);
            var raw = await deviceResponse.Content.ReadAsStringAsync();
            using var completed = await _client.PostAsJsonAsync($"/api/compliance/it/rt/relay/{relay.RelayId}/complete",
                new RtBrowserRelayCompleteRequest(raw, 200));
            return ParseHttp(completed.IsSuccessStatusCode, await completed.Content.ReadAsStringAsync());
        }
        Assert.Null(outcome.Result!.Relay);
        return outcome;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Explicit_live_configuration_sends_commands_for_every_brand_and_path(string brand, string path)
    {
        Start();
        string[] operations = path == "cli" ? ["z-report"] : ["sale", "annulment", "refund", "z-report", "test-print"];
        foreach (var transport in Transports(path))
        foreach (var operation in operations)
        {
            await ConfigureRawAsync(brand, transport, "false");
            _sent.Clear();
            _relayCommands.Clear();
            _events.Clear();

            var outcome = await InvokeAsync(path, operation);
            if (!Supported(brand, transport, operation))
            {
                Assert.False(outcome.Success, outcome.Text);
                Assert.Empty(_sent);
                Assert.Empty(PendingRelays());
                continue;
            }

            Assert.True(outcome.Success, outcome.Text);
            outcome = await CompleteIfRelayAsync(outcome, transport, brand);
            Assert.True(outcome.Success, outcome.Text);
            if (brand == "simulator")
            {
                Assert.Empty(_sent);
                Assert.Equal("simulator", outcome.Result!.Mode);
                continue;
            }

            var sent = Assert.Single(_sent);
            Assert.StartsWith("http://192.168.1.50/", sent.Url);
            Assert.Equal(transport == "browser-relay" ? 1 : 0, _relayCommands.Count);
            Assert.Contains(operation switch
            {
                "sale" => brand == "rch" ? "=K" : "<beginFiscalReceipt",
                "annulment" => brand == "epson" ? "VOID " : "<beginRtDocAnnulment",
                "refund" => brand == "epson" ? "REFUND " : "<beginRtDocAnnulment",
                "z-report" => brand == "rch" ? "=C3" : "<printZReport",
                "test-print" => "HotelDruid RT Test Print",
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            }, sent.Body);

            if (outcome.Result!.Receipt is { } receipt)
            {
                Assert.False(receipt.IsDryRun);
                Assert.False(receipt.IsSimulated);
                var stored = await _client.GetFromJsonAsync<RtReceiptRecord>(
                    $"/api/compliance/it/rt/receipts/by-payment/{receipt.PaymentJournalId}", Json);
                Assert.False(stored!.IsDryRun);
            }
            if (outcome.Result.ZReport is { } z)
            {
                Assert.False(z.IsDryRun);
                Assert.False(z.IsSimulated);
            }
            Assert.DoesNotContain(_events, e => e.Type == "compliance.it.rt.dry_run_simulated");
        }
    }

    [Theory]
    [InlineData("direct-http")]
    [InlineData("browser-relay")]
    public async Task Missing_setting_defaults_to_dry_run(string transport)
    {
        Start();
        Assert.True(new ItalyRtSettingsDto().DryRunOnly);
        await ConfigureAsync("custom", transport, dryRun: null);
        await AssertDryRunAsync("api", "custom", transport, "sale");
        await ConfigureRawAsync("custom", transport, null);
        await AssertDryRunAsync("api", "custom", transport, "sale");
        await AssertDryRunAsync("cli", "custom", transport, "z-report");
        var status = await _client.GetFromJsonAsync<RtStatusSummaryDto>("/api/compliance/it/rt/status", Json);
        Assert.True(status!.DryRunOnly);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"false\"")]
    [InlineData("\"invalid\"")]
    [InlineData("0")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("true")]
    public async Task Unparseable_setting_remains_dry_run_in_persisted_configuration(string rawValue)
    {
        Start();
        foreach (var transport in new[] { "direct-http", "browser-relay" })
        {
            await PersistRawSettingAsync(transport, rawValue);
            await AssertDryRunAsync("api", "custom", transport, "sale");
            await AssertDryRunAsync("cli", "custom", transport, "z-report");
        }
    }

    private async Task PersistRawSettingAsync(string transport, string? rawValue)
    {
        await ConfigureAsync("custom", transport, dryRun: false);
        var kv = _factory.Services.GetRequiredService<IKeyValueStore>();
        var index = await kv.GetIndexAsync("system_configuration");
        var id = index["system"];
        var node = (await kv.GetAsync<JsonObject>("system_configuration", id))!;
        var rt = node["compliance"]!["italy"]!["rt"]!.AsObject();
        if (rawValue is null)
            rt.Remove("dryRunOnly");
        else
            rt["dryRunOnly"] = JsonNode.Parse(rawValue);
        await kv.UpdateAsync("system_configuration", id, node);
    }

    [Fact]
    public async Task Persisted_configuration_without_setting_is_dry_run()
    {
        Start();
        await PersistRawSettingAsync("direct-http", null);
        await AssertDryRunAsync("api", "custom", "direct-http", "sale");
        await PersistRawSettingAsync("browser-relay", null);
        await AssertDryRunAsync("api", "custom", "browser-relay", "sale");
    }

    [Theory]
    [InlineData("epson", "direct-http")]
    [InlineData("custom", "direct-http")]
    [InlineData("rch", "direct-http")]
    [InlineData("epson", "browser-relay")]
    [InlineData("custom", "browser-relay")]
    public async Task Dry_run_allows_only_read_only_status_query(string brand, string transport)
    {
        Start();
        await ConfigureAsync(brand, transport, dryRun: true);
        foreach (var path in new[] { transport == "browser-relay" ? "relay" : "direct", "api", "mcp" })
        {
            _sent.Clear();
            var outcome = await InvokeAsync(path, "status");
            Assert.True(outcome.Success, outcome.Text);
            outcome = await CompleteIfRelayAsync(outcome, transport, brand);
            Assert.True(outcome.Success, outcome.Text);
            var sent = Assert.Single(_sent);
            Assert.Contains(brand == "rch" ? "<cmd>=s</cmd>" : "<queryPrinterStatus", sent.Body);
        }
    }

    [Fact]
    public async Task Dry_run_preview_matches_the_payload_sent_later_in_live_mode()
    {
        Start();
        foreach (var operation in new[] { "sale", "annulment", "refund", "z-report", "test-print" })
        {
            _sent.Clear();
            await ConfigureAsync("custom", "direct-http", dryRun: true);
            var preview = await InvokeAsync("api", operation);
            Assert.True(preview.Success, preview.Text);
            Assert.Empty(_sent);

            await ConfigureAsync("custom", "direct-http", dryRun: false);
            var live = await InvokeAsync("api", operation);
            Assert.True(live.Success, live.Text);
            Assert.Equal(preview.Result!.DryRunPreview!.Body, Assert.Single(_sent).Body);
            Assert.Equal(preview.Result.DryRunPreview.TargetUrl, _sent[0].Url);
        }
    }

    [Fact]
    public async Task Real_receipts_are_preserved_and_simulated_receipts_cannot_be_annulled_live()
    {
        Start();
        var service = _factory.Services.GetRequiredService<ItalyRtService>();
        var sale = new RtSaleRequest("same-payment", "bk", null, null, "cash", 120m, DateOnly.FromDateTime(Now));

        await ConfigureAsync("epson", "direct-http", dryRun: true);
        var dry = await service.IssueReceiptAsync(sale with { PaymentJournalId = "dry-payment" });
        Assert.True(dry!.IsDryRun);

        var annul = new RtAnnulmentRequest("refund-payment", "dry-payment", null, null, null, null, "refund", "bk", "cash", 120m);
        var dryAnnul = await service.IssueAnnulmentAsync(annul);
        Assert.True(dryAnnul!.IsDryRun);

        await ConfigureAsync("epson", "direct-http", dryRun: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAnnulmentAsync(annul));
        Assert.Empty(_sent);

        var live = await service.IssueReceiptAsync(sale);
        await service.RunZReportAsync(new RtZReportRequest(DateOnly.FromDateTime(Now)));
        var lastZ = (await service.GetStatusAsync())!.LastZReport;
        _sent.Clear();

        await ConfigureAsync("epson", "browser-relay", dryRun: true);
        var second = await service.IssueReceiptAsync(sale);
        await service.RunZReportAsync(new RtZReportRequest(DateOnly.FromDateTime(Now)));
        Assert.True(second!.IsDryRun);
        Assert.Empty(_sent);
        Assert.Equal(live!.Receipt!.ReceiptId, (await service.GetReceiptByPaymentJournalIdAsync("same-payment"))!.ReceiptId);
        Assert.Equal(lastZ!.ZReportId, (await service.GetStatusAsync())!.LastZReport!.ZReportId);
    }

    [Fact]
    public async Task Dispatch_time_configuration_read_failure_is_dry_run()
    {
        Start();
        await ConfigureAsync("epson", "direct-http", dryRun: false);
        var service = _factory.Services.GetRequiredService<ItalyRtService>();
        _config.FailOnReadAfter = 1;
        var result = await service.RunZReportAsync(new RtZReportRequest(DateOnly.FromDateTime(Now)));
        Assert.True(result!.IsDryRun);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task Every_registered_brand_is_covered_and_pack_rejects_direct_dry_run_transmission()
    {
        Start();
        await ConfigureAsync("epson", "direct-http", dryRun: true);
        var loader = _factory.Services.GetRequiredService<CountryComplianceLoader>();
        var config = (await _config.GetAsync())!;
        var pack = Assert.IsAssignableFrom<IItalyRtPackContributor>(loader.GetEnabledPack("IT", config));
        Assert.Equal(Brands.OrderBy(x => x), pack.GetSupportedRtBrands().Select(b => b.BrandId).OrderBy(x => x));

        var command = pack.BuildRtZReportCommand(config, new RtZReportRequest(DateOnly.FromDateTime(Now)), null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pack.ExecuteRtCommandDirectAsync(config, command, _device));
        await Assert.ThrowsAsync<InvalidOperationException>(() => pack.ExecuteRtCommandDirectAsync(config, command with { Operation = "status" }, _device));
        Assert.Empty(_sent);
    }
}
