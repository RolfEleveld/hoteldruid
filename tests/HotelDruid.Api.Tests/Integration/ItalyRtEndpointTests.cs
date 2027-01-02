using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class ItalyRtEndpointTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private sealed class MutableBillingClock(DateTime start) : IBillingClock
    {
        public DateTime UtcNow { get; set; } = start;
    }

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private MutableBillingClock _clock = null!;
    private string _root = null!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        if (!string.IsNullOrWhiteSpace(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        await Task.CompletedTask;
    }

    private void Start(DateTime startUtc)
    {
        _root = Path.Combine(Path.GetTempPath(), "hd-it-rt-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_root);
        _clock = new MutableBillingClock(startUtc);

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(_clock);
            });
        });
        _client = _factory.CreateClient();
    }

    private static ItalyRtSettingsDto BuildValidRtSettings(string brand = "simulator", string transport = "simulator") => new()
    {
        Enabled = true,
        Brand = brand,
        Model = brand == "epson" ? "FP-81 II RT" : brand == "custom" ? "K3 F RT" : "Simulator-DryRun",
        Transport = transport,
        Host = brand == "simulator" ? null : "192.168.1.50",
        Port = brand == "simulator" ? null : 80,
        DeviceMatricola = brand == "simulator" ? null : "99RT9876543",
        OperatorCode = "1",
        DryRunOnly = true,
        AuthUsername = brand == "custom" ? "admin" : null,
        DepartmentMappings =
        [
            new ItalyRtDepartmentMappingDto { VatCategoryCode = "accommodation", DepartmentNumber = 1, Description = "Alloggio" }
        ],
        PaymentMappings =
        [
            new ItalyRtPaymentMappingDto { PaymentMethod = "cash", TenderCategory = "cash", DevicePaymentType = "0", DevicePaymentIndex = "0", Label = "CONTANTI" },
            new ItalyRtPaymentMappingDto { PaymentMethod = "card", TenderCategory = "electronic", DevicePaymentType = "2", DevicePaymentIndex = "1", Label = "CARTA" }
        ]
    };

    private async Task SaveConfigAsync(SystemConfiguration config)
    {
        var store = _factory.Services.GetRequiredService<ISystemConfigurationStore>();
        await store.SaveAsync(config);
    }

    [Fact]
    public async Task Gating_returns_404_unless_both_Italy_pack_and_RT_are_enabled()
    {
        Start(new DateTime(2027, 5, 1, 10, 0, 0, DateTimeKind.Utc));

        // 1. Neither enabled
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/compliance/it/rt/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/compliance/it/rt/z-report", new RtZReportRequest())).StatusCode);

        // 2. Italy pack enabled, RT disabled
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Rt = new ItalyRtSettingsDto { Enabled = false }
                }
            }
        });
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/compliance/it/rt/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/compliance/it/rt/receipts", new RtSaleRequest("p1", "b1", null, null, "cash", 100m))).StatusCode);

        // 3. Italy pack disabled, RT enabled
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = false,
                    Rt = BuildValidRtSettings()
                }
            }
        });
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/compliance/it/rt/status")).StatusCode);
    }

    [Fact]
    public async Task Missing_config_returns_HTTP_400_with_missingItems()
    {
        Start(new DateTime(2027, 5, 1, 10, 0, 0, DateTimeKind.Utc));
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Rt = new ItalyRtSettingsDto { Enabled = true, Brand = "epson", Transport = "direct-http" }
                }
            }
        });

        var resp = await _client.PostAsJsonAsync("/api/compliance/it/rt/receipts", new RtSaleRequest("p1", "b1", null, null, "cash", 100m));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("Compliance.Italy.Rt.Host", body);
        Assert.Contains("Compliance.Italy.Rt.DeviceMatricola", body);
    }

    [Fact]
    public async Task Simulator_receipt_annulment_and_daily_closure_persist_and_skip_corrispettivi_run_due()
    {
        Start(new DateTime(2027, 5, 2, 12, 0, 0, DateTimeKind.Utc));
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Corrispettivi = new ItalyCorrispettiviSettingsDto
                    {
                        Enabled = true,
                        ProcedureMode = "rt",
                        VatNumber = "12345678901",
                        DeviceId = "99RT9876543"
                    },
                    Rt = BuildValidRtSettings("simulator", "simulator")
                }
            }
        });

        // Issue receipt
        var issueResp = await _client.PostAsJsonAsync("/api/compliance/it/rt/receipts", new RtSaleRequest(
            PaymentJournalId: "jrn-100",
            BookingId: "bk-100",
            FolioId: "fol-100",
            InvoiceId: null,
            PaymentMethod: "card",
            GrossAmount: 180m,
            ReceiptDate: new DateOnly(2027, 5, 2)));
        Assert.True(issueResp.IsSuccessStatusCode, await issueResp.Content.ReadAsStringAsync());
        var issued = await issueResp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.NotNull(issued?.Receipt);
        Assert.Equal("simulator", issued!.Mode);
        Assert.Equal("electronic", issued.Receipt!.TenderCategory);
        Assert.False(string.IsNullOrWhiteSpace(issued.Receipt.DocumentNumber));
        Assert.False(string.IsNullOrWhiteSpace(issued.Receipt.ZReportNumber));

        // Stored on payment record lookup
        var byPay = await _client.GetFromJsonAsync<RtReceiptRecord>("/api/compliance/it/rt/receipts/by-payment/jrn-100", Json);
        Assert.NotNull(byPay);
        Assert.Equal(issued.Receipt.DocumentNumber, byPay!.DocumentNumber);
        Assert.Equal(issued.Receipt.ZReportNumber, byPay.ZReportNumber);

        // Annul referencing only OriginalPaymentJournalId (auto-resolves original doc/Z/date)
        var annulResp = await _client.PostAsJsonAsync("/api/compliance/it/rt/annulments", new RtAnnulmentRequest(
            RefundPaymentJournalId: "jrn-101",
            OriginalPaymentJournalId: "jrn-100",
            OriginalDocumentNumber: null,
            OriginalZReportNumber: null,
            OriginalReceiptDate: null,
            OriginalDeviceMatricola: null,
            Kind: "refund",
            BookingId: "bk-100",
            PaymentMethod: "card",
            GrossAmount: 180m));
        Assert.Equal(HttpStatusCode.OK, annulResp.StatusCode);
        var annulled = await annulResp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.Equal(issued.Receipt.DocumentNumber, annulled!.Receipt!.OriginalDocumentNumber);
        Assert.Equal(issued.Receipt.ZReportNumber, annulled.Receipt.OriginalZReportNumber);

        // Daily closure (Z-report)
        var zResp = await _client.PostAsJsonAsync("/api/compliance/it/rt/z-report", new RtZReportRequest(new DateOnly(2027, 5, 2)));
        Assert.Equal(HttpStatusCode.OK, zResp.StatusCode);
        var zResult = await zResp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.NotNull(zResult?.ZReport?.ZReportNumber);

        // run-due skips corrispettivi when RT is active
        var runDueResp = await _client.PostAsJsonAsync("/api/compliance/IT/run-due", new ComplianceRunDueRequest(new DateOnly(2027, 5, 2)));
        Assert.Equal(HttpStatusCode.OK, runDueResp.StatusCode);
        var runDue = await runDueResp.Content.ReadFromJsonAsync<ComplianceRunDueResult>(Json);
        Assert.Contains(runDue!.Results, i => i.ObligationId == ItalyComplianceRegistration.CorrispettiviObligationId && i.Status == "skipped-rt-active");
    }

    [Fact]
    public async Task Browser_relay_flow_in_dry_run_returns_preview_without_relay_command()
    {
        Start(new DateTime(2027, 5, 3, 14, 0, 0, DateTimeKind.Utc));
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Rt = BuildValidRtSettings("custom", "browser-relay")
                }
            }
        });

        // Save password in secret store (never returned in status)
        var credResp = await _client.PutAsJsonAsync("/api/compliance/it/rt/credentials", new RtCredentialsUpdateRequest("super-secret-pw"));
        Assert.Equal(HttpStatusCode.OK, credResp.StatusCode);
        var status = await _client.GetFromJsonAsync<RtStatusSummaryDto>("/api/compliance/it/rt/status", Json);
        Assert.True(status!.HasAuthPassword);

        // Dry-run must not hand a fiscal command to the browser.
        var relayResp = await _client.PostAsJsonAsync("/api/compliance/it/rt/receipts", new RtSaleRequest(
            "jrn-relay-1", "bk-relay-1", null, null, "cash", 120m, new DateOnly(2027, 5, 3)));
        Assert.True(relayResp.IsSuccessStatusCode, await relayResp.Content.ReadAsStringAsync());
        var result = await relayResp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.Equal("dry-run", result!.Mode);
        Assert.True(result.IsDryRun);
        Assert.Null(result.Relay);
        Assert.NotNull(result.DryRunPreview);
        Assert.Equal("DRY RUN — NOT SENT", result.DryRunPreview!.Label);
        Assert.Equal("http://192.168.1.50/xml/printer.htm", result.DryRunPreview.TargetUrl);
        Assert.Contains("<printerFiscalReceipt>", result.DryRunPreview.Body);

        var relayDir = Path.Combine(_root, "compliance", "IT", "rt", "relays");
        Assert.True(!Directory.Exists(relayDir) || Directory.GetFiles(relayDir).Length == 0);

        var stored = await _client.GetFromJsonAsync<RtReceiptRecord>("/api/compliance/it/rt/receipts/by-payment/jrn-relay-1", Json);
        Assert.True(stored!.IsDryRun);
        Assert.True(stored.IsSimulated);
        Assert.Equal("dry-run", stored.Status);
    }

    [Fact]
    public async Task Browser_relay_flow_with_explicit_live_mode_returns_command_and_completes_on_response_postback()
    {
        Start(new DateTime(2027, 5, 3, 14, 0, 0, DateTimeKind.Utc));
        var liveSettings = BuildValidRtSettings("custom", "browser-relay");
        liveSettings.DryRunOnly = false;
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Rt = liveSettings
                }
            }
        });

        // Save password in secret store (never returned in status)
        var credResp = await _client.PutAsJsonAsync("/api/compliance/it/rt/credentials", new RtCredentialsUpdateRequest("super-secret-pw"));
        Assert.Equal(HttpStatusCode.OK, credResp.StatusCode);
        var status = await _client.GetFromJsonAsync<RtStatusSummaryDto>("/api/compliance/it/rt/status", Json);
        Assert.True(status!.HasAuthPassword);

        // Request sale -> browser-relay challenge
        var relayResp = await _client.PostAsJsonAsync("/api/compliance/it/rt/receipts", new RtSaleRequest(
            "jrn-relay-1", "bk-relay-1", null, null, "cash", 120m, new DateOnly(2027, 5, 3)));
        Assert.True(relayResp.IsSuccessStatusCode, await relayResp.Content.ReadAsStringAsync());
        var challenge = await relayResp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.Equal("browser-relay", challenge!.Mode);
        Assert.NotNull(challenge.Relay);
        Assert.Equal("http://192.168.1.50/xml/printer.htm", challenge.Relay!.TargetUrl);
        Assert.Contains("<printerFiscalReceipt>", challenge.Relay.Body);

        // Desk browser posts raw Custom XML response back
        var deviceXml = """<response success="true" code="0" status="OK"><addInfo><fiscalDoc>0088</fiscalDoc><nClose>0012</nClose><date>03052027</date></addInfo></response>""";
        var completeResp = await _client.PostAsJsonAsync($"/api/compliance/it/rt/relay/{challenge.Relay.RelayId}/complete",
            new RtBrowserRelayCompleteRequest(deviceXml, 200));
        Assert.Equal(HttpStatusCode.OK, completeResp.StatusCode);
        var completed = await completeResp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.Equal("0088", completed!.Receipt!.DocumentNumber);
        Assert.Equal("0012", completed.Receipt.ZReportNumber);

        // Verify stored on payment record
        var stored = await _client.GetFromJsonAsync<RtReceiptRecord>("/api/compliance/it/rt/receipts/by-payment/jrn-relay-1", Json);
        Assert.Equal("0088", stored!.DocumentNumber);
    }

    [Fact]
    public async Task Sale_covered_by_FatturaPA_skips_RT()
    {
        Start(new DateTime(2027, 5, 4, 10, 0, 0, DateTimeKind.Utc));
        await SaveConfigAsync(new SystemConfiguration
        {
            CountryCode = "IT",
            FatturaPa = new FatturaPaSettingsDto
            {
                Enabled = true,
                SdiRegistrationId = "SDI-REG-01",
                DryRunOnly = true
            },
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Rt = BuildValidRtSettings("simulator", "simulator")
                }
            }
        });

        // Seed an issued FatturaPA invoice for booking bk-fpa-1
        var kv = _factory.Services.GetRequiredService<IKeyValueStore>();
        await kv.PutAsync("billing_issued", "inv-fpa-1", new BillingIssuedSnapshotStorage
        {
            Type = "invoice",
            Number = "2027-0001",
            BookingId = "bk-fpa-1",
            FolioId = "fol-fpa-1",
            GrossTotal = 300m,
            IssuedUtc = _clock.UtcNow
        });

        var resp = await _client.PostAsJsonAsync("/api/compliance/it/rt/receipts", new RtSaleRequest(
            "jrn-fpa-1", "bk-fpa-1", "fol-fpa-1", null, "cash", 300m, new DateOnly(2027, 5, 4)));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await resp.Content.ReadFromJsonAsync<RtActionResponse>(Json);
        Assert.Equal("skipped", result!.Mode);
        Assert.True(result.Receipt!.Skipped);
        Assert.Contains("2027-0001", result.Receipt.SkipReason!);
    }
}
