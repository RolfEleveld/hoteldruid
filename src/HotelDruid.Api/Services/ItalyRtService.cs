using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Orchestrates Italy Registratore Telematico (RT) device operations using the lazily loaded
/// HotelDruid.Compliance.Italy pack via CountryComplianceLoader.
/// Stores all RT state, payment receipt attachments, Z-reports, pending browser relays, and
/// device credentials in individual JSON files (no database).
/// </summary>
public sealed class ItalyRtService(
    CountryComplianceLoader loader,
    ISystemConfigurationStore configStore,
    IKeyValueStore store,
    ComplianceTaxRateService taxRateService,
    IBillingClock clock,
    string dataRoot,
    IEventPublisher? eventService = null,
    HttpClient? httpClient = null,
    ILogger<ItalyRtService>? logger = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly HttpClient _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _secretGate = new(1, 1);

    private string RtRoot => Path.Combine(dataRoot, "compliance", "IT", "rt");
    private string SecretsPath => Path.Combine(RtRoot, "rt-secrets.json");
    private string ReceiptsDir => Path.Combine(RtRoot, "receipts");
    private string PaymentIndexDir => Path.Combine(RtRoot, "payment-index");
    private string ZReportsDir => Path.Combine(RtRoot, "z-reports");
    private string RelaysDir => Path.Combine(RtRoot, "relays");
    private string LastStatusPath => Path.Combine(RtRoot, "last-status.json");
    private string LastZReportPath => Path.Combine(RtRoot, "last-z-report.json");

    private async Task<(SystemConfiguration Config, IItalyRtPackContributor Pack)?> ResolveActiveAsync()
    {
        var config = await configStore.GetAsync();
        if (!ItalyComplianceRegistration.IsRtEnabled(config))
            return null;

        var pack = loader.GetEnabledPack(ItalyComplianceRegistration.CountryCode, config) as IItalyRtPackContributor;
        return pack is null ? null : (config!, pack);
    }

    public async Task<RtStatusSummaryDto?> GetStatusAsync()
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;
        var rt = config.Compliance!.Italy!.Rt!;
        var vatTable = await taxRateService.GetAsync("IT", "it-vat");
        var validation = pack.ValidateRtConfiguration(config, vatTable);
        var brand = pack.GetRtBrand(rt.Brand);
        var hasPassword = !string.IsNullOrEmpty(await ReadSecretPasswordAsync());
        var lastStatus = await ReadJsonFileAsync<RtDeviceStatusResult>(LastStatusPath);
        var lastZReport = await ReadJsonFileAsync<RtZReportRecord>(LastZReportPath);

        return new RtStatusSummaryDto(
            PackEnabled: true,
            RtEnabled: true,
            Brand: rt.Brand ?? "simulator",
            Model: rt.Model,
            Transport: rt.Transport ?? "simulator",
            BrowserRelaySupported: brand?.BrowserRelaySupported ?? false,
            SpecVerified: brand?.SpecVerified ?? false,
            DryRunOnly: IsDryRun(rt),
            HasAuthPassword: hasPassword,
            ValidationErrors: validation.MissingItems,
            LastStatus: lastStatus,
            LastZReport: lastZReport,
            SupportedBrands: pack.GetSupportedRtBrands().ToList());
    }

    public async Task<bool?> UpdateCredentialsAsync(RtCredentialsUpdateRequest request)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        if (request.Password is null)
            return !string.IsNullOrEmpty(await ReadSecretPasswordAsync());

        await _secretGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(RtRoot);
            var trimmed = request.Password;
            var model = new RtSecretFile { AuthPassword = string.IsNullOrEmpty(trimmed) ? null : trimmed };
            var temp = SecretsPath + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(model, JsonOptions));
            File.Move(temp, SecretsPath, overwrite: true);
            return !string.IsNullOrEmpty(model.AuthPassword);
        }
        finally
        {
            _secretGate.Release();
        }
    }

    public async Task<RtActionResponse?> ProbeStatusAsync(string? actor = null, CancellationToken cancellationToken = default)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;
        var password = await ReadSecretPasswordAsync();
        var cmd = pack.BuildRtStatusCommand(config, password);

        try
        {
            var dispatch = await DispatchRtCommandAsync(config, pack, cmd, new RtDispatchContext("status", Actor: actor), cancellationToken);
            if (dispatch.Immediate is not null) return dispatch.Immediate;
            var raw = dispatch.RawResponse!;
            var status = pack.ParseRtStatusResponse(config, raw, clock.UtcNow);
            await WriteJsonFileAsync(LastStatusPath, status);
            return new RtActionResponse(cmd.IsSimulated ? "simulator" : "direct", DeviceStatus: status, Note: status.Note);
        }
        catch (Exception ex) when (ex is not ComplianceValidationException and not RtOperationNotSupportedException)
        {
            await PublishErrorAsync("status", ex.Message, actor);
            throw;
        }
    }

    public async Task<RtActionResponse?> TestPrintAsync(string? actor = null, CancellationToken cancellationToken = default)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;
        var password = await ReadSecretPasswordAsync();
        var cmd = pack.BuildRtTestPrintCommand(config, password);

        try
        {
            var dispatch = await DispatchRtCommandAsync(config, pack, cmd, new RtDispatchContext("test-print", Actor: actor), cancellationToken);
            if (dispatch.Immediate is not null) return dispatch.Immediate;
            var raw = dispatch.RawResponse!;
            var status = pack.ParseStatusResponseSafe(config, raw, clock.UtcNow);
            await WriteJsonFileAsync(LastStatusPath, status);
            return new RtActionResponse(cmd.IsSimulated ? "simulator" : "direct", DeviceStatus: status, Note: "Non-fiscal test print sent.");
        }
        catch (Exception ex) when (ex is not ComplianceValidationException and not RtOperationNotSupportedException)
        {
            await PublishErrorAsync("test-print", ex.Message, actor);
            throw;
        }
    }

    public async Task<RtActionResponse?> IssueReceiptAsync(RtSaleRequest request, string? actor = null, CancellationToken cancellationToken = default)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;

        // Sales already covered by FatturaPA skip the RT (D.Lgs. 127/2015 Art. 2)
        var fatturaInvoiceNumber = await FindCoveringFatturaPaInvoiceNumberAsync(config, request.InvoiceId, request.BookingId, request.FolioId);
        if (fatturaInvoiceNumber is not null)
        {
            var skipReason = $"Covered by FatturaPA invoice {fatturaInvoiceNumber}; documento commerciale skipped.";
            var skipped = new RtReceiptRecord(
                ReceiptId: $"rt-skip-{Guid.NewGuid():N}",
                PaymentJournalId: request.PaymentJournalId,
                BookingId: request.BookingId,
                FolioId: request.FolioId,
                Kind: "sale",
                Brand: config.Compliance!.Italy!.Rt!.Brand ?? "simulator",
                Model: config.Compliance.Italy.Rt.Model,
                DeviceMatricola: config.Compliance.Italy.Rt.DeviceMatricola,
                DocumentNumber: null,
                ZReportNumber: null,
                ReceiptDate: request.ReceiptDate ?? DateOnly.FromDateTime(clock.UtcNow),
                GrossAmount: request.GrossAmount,
                PaymentMethod: request.PaymentMethod,
                TenderCategory: "skipped",
                OriginalDocumentNumber: null,
                OriginalZReportNumber: null,
                OriginalReceiptDate: null,
                IsSimulated: string.Equals(config.Compliance.Italy.Rt.Brand, "simulator", StringComparison.OrdinalIgnoreCase),
                Skipped: true,
                SkipReason: skipReason,
                Status: "skipped-fatturapa",
                RecordedAtUtc: clock.UtcNow,
                Note: skipReason);

            await PersistReceiptAsync(skipped);
            await PublishEventAsync("compliance.it.rt.receipt_skipped_fatturapa", "rt-receipt", skipped.ReceiptId, actor, new Dictionary<string, object?>
            {
                ["receiptId"] = skipped.ReceiptId,
                ["paymentJournalId"] = skipped.PaymentJournalId,
                ["bookingId"] = skipped.BookingId,
                ["invoiceNumber"] = fatturaInvoiceNumber,
                ["grossAmount"] = skipped.GrossAmount
            });
            return new RtActionResponse("skipped", Receipt: skipped, Note: skipReason);
        }

        var vatTable = await taxRateService.GetAsync("IT", "it-vat");
        var password = await ReadSecretPasswordAsync();
        var cmd = pack.BuildRtSaleCommand(config, vatTable, request, password);
        var tenderCategory = pack.ResolveRtTenderCategory(config, request.PaymentMethod);

        try
        {
            var dispatch = await DispatchRtCommandAsync(config, pack, cmd, new RtDispatchContext("sale", Sale: request, TenderCategory: tenderCategory, Actor: actor), cancellationToken);
            if (dispatch.Immediate is not null) return dispatch.Immediate;
            var raw = dispatch.RawResponse!;
            var record = pack.ParseRtSaleResponse(config, request, tenderCategory, raw, clock.UtcNow) with { IsDryRun = dispatch.DryRun && cmd.IsSimulated };
            await PersistReceiptAsync(record);
            await PublishReceiptEventAsync("compliance.it.rt.receipt_issued", record, actor);
            return new RtActionResponse(cmd.IsSimulated ? "simulator" : "direct", Receipt: record, Note: record.Note, IsDryRun: record.IsDryRun);
        }
        catch (Exception ex) when (ex is not ComplianceValidationException and not RtOperationNotSupportedException)
        {
            await PublishErrorAsync("sale", ex.Message, actor);
            throw;
        }
    }

    public async Task<RtActionResponse?> IssueAnnulmentAsync(RtAnnulmentRequest request, string? actor = null, CancellationToken cancellationToken = default)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;

        // Auto-resolve original document number, Z number, date, and matricola from stored payment receipt if OriginalPaymentJournalId is given
        var enriched = request;
        if (!string.IsNullOrWhiteSpace(request.OriginalPaymentJournalId)
            && (string.IsNullOrWhiteSpace(request.OriginalDocumentNumber)
                || string.IsNullOrWhiteSpace(request.OriginalZReportNumber)
                || request.OriginalReceiptDate is null))
        {
            var original = await GetReceiptByPaymentJournalIdAsync(request.OriginalPaymentJournalId);
            if (original is not null)
            {
                enriched = request with
                {
                    OriginalDocumentNumber = request.OriginalDocumentNumber ?? original.DocumentNumber,
                    OriginalZReportNumber = request.OriginalZReportNumber ?? original.ZReportNumber,
                    OriginalReceiptDate = request.OriginalReceiptDate ?? original.ReceiptDate,
                    OriginalDeviceMatricola = request.OriginalDeviceMatricola ?? original.DeviceMatricola,
                    BookingId = request.BookingId ?? original.BookingId
                };
            }
        }

        RtReceiptRecord? originalReceipt = string.IsNullOrWhiteSpace(request.OriginalPaymentJournalId)
            ? null
            : await ReadJsonFileAsync<RtReceiptRecord>(Path.Combine(PaymentIndexDir, SanitizeSegment(request.OriginalPaymentJournalId) + ".json"));

        var vatTable = await taxRateService.GetAsync("IT", "it-vat");
        var password = await ReadSecretPasswordAsync();
        var cmd = pack.BuildRtAnnulmentCommand(config, vatTable, enriched, password);
        var tenderCategory = pack.ResolveRtTenderCategory(config, enriched.PaymentMethod);

        try
        {
            var dispatch = await DispatchRtCommandAsync(config, pack, cmd, new RtDispatchContext("annulment", Annulment: enriched, TenderCategory: tenderCategory, Actor: actor,
                OriginalIsNonFiscal: originalReceipt is not null && (originalReceipt.IsSimulated || originalReceipt.IsDryRun || originalReceipt.Skipped)), cancellationToken);
            if (dispatch.Immediate is not null) return dispatch.Immediate;
            var raw = dispatch.RawResponse!;
            var record = pack.ParseRtAnnulmentResponse(config, enriched, tenderCategory, raw, clock.UtcNow) with { IsDryRun = dispatch.DryRun && cmd.IsSimulated };
            await PersistReceiptAsync(record);
            await PublishReceiptEventAsync("compliance.it.rt.receipt_annulled", record, actor);
            return new RtActionResponse(cmd.IsSimulated ? "simulator" : "direct", Receipt: record, Note: record.Note, IsDryRun: record.IsDryRun);
        }
        catch (Exception ex) when (ex is not ComplianceValidationException and not RtOperationNotSupportedException)
        {
            await PublishErrorAsync("annulment", ex.Message, actor);
            throw;
        }
    }

    public async Task<RtActionResponse?> RunZReportAsync(RtZReportRequest? request = null, string? actor = null, CancellationToken cancellationToken = default)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;
        var req = request ?? new RtZReportRequest(DateOnly.FromDateTime(clock.UtcNow));
        var password = await ReadSecretPasswordAsync();
        var cmd = pack.BuildRtZReportCommand(config, req, password);

        try
        {
            var dispatch = await DispatchRtCommandAsync(config, pack, cmd, new RtDispatchContext("z-report", ZReport: req, Actor: actor), cancellationToken);
            if (dispatch.Immediate is not null) return dispatch.Immediate;
            var raw = dispatch.RawResponse!;
            var zReport = pack.ParseRtZReportResponse(config, req, raw, clock.UtcNow) with { IsDryRun = dispatch.DryRun && cmd.IsSimulated };
            await PersistZReportAsync(zReport);
            await PublishZReportEventAsync(zReport, actor);
            return new RtActionResponse(cmd.IsSimulated ? "simulator" : "direct", ZReport: zReport, Note: zReport.Note, IsDryRun: zReport.IsDryRun);
        }
        catch (Exception ex) when (ex is not ComplianceValidationException and not RtOperationNotSupportedException)
        {
            await PublishErrorAsync("z-report", ex.Message, actor);
            throw;
        }
    }

    public async Task<RtActionResponse?> CompleteBrowserRelayAsync(string relayId, RtBrowserRelayCompleteRequest request, string? actor = null)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        var (config, pack) = active.Value;
        var relayPath = Path.Combine(RelaysDir, SanitizeSegment(relayId) + ".json");
        var pending = await ReadJsonFileAsync<PendingRtRelay>(relayPath);
        if (pending is null)
            throw new KeyNotFoundException($"Pending RT browser relay '{relayId}' was not found or has already been completed.");
        if (pending.ExpiresAtUtc < clock.UtcNow)
        {
            TryDeleteFile(relayPath);
            throw new InvalidOperationException($"Pending RT browser relay '{relayId}' has expired.");
        }

        if (string.IsNullOrWhiteSpace(request.RawResponse))
            throw new InvalidOperationException("rawResponse is required to complete an RT browser relay.");

        var effectiveActor = actor ?? pending.Actor;
        try
        {
            RtActionResponse response;
            switch (pending.Operation)
            {
                case "sale":
                {
                    var record = pack.ParseRtSaleResponse(config, pending.SaleRequest!, pending.TenderCategory ?? "cash", request.RawResponse, clock.UtcNow);
                    await PersistReceiptAsync(record);
                    await PublishReceiptEventAsync("compliance.it.rt.receipt_issued", record, effectiveActor);
                    response = new RtActionResponse("browser-relay", Receipt: record, Note: record.Note);
                    break;
                }
                case "annulment":
                {
                    var record = pack.ParseRtAnnulmentResponse(config, pending.AnnulmentRequest!, pending.TenderCategory ?? "cash", request.RawResponse, clock.UtcNow);
                    await PersistReceiptAsync(record);
                    await PublishReceiptEventAsync("compliance.it.rt.receipt_annulled", record, effectiveActor);
                    response = new RtActionResponse("browser-relay", Receipt: record, Note: record.Note);
                    break;
                }
                case "z-report":
                {
                    var zReport = pack.ParseRtZReportResponse(config, pending.ZReportRequest ?? new RtZReportRequest(), request.RawResponse, clock.UtcNow);
                    await PersistZReportAsync(zReport);
                    await PublishZReportEventAsync(zReport, effectiveActor);
                    response = new RtActionResponse("browser-relay", ZReport: zReport, Note: zReport.Note);
                    break;
                }
                case "status":
                case "test-print":
                {
                    var status = pack.ParseStatusResponseSafe(config, request.RawResponse, clock.UtcNow);
                    await WriteJsonFileAsync(LastStatusPath, status);
                    response = new RtActionResponse("browser-relay", DeviceStatus: status, Note: status.Note);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unsupported relay operation '{pending.Operation}'.");
            }

            TryDeleteFile(relayPath);
            return response;
        }
        catch (Exception ex)
        {
            await PublishErrorAsync(pending.Operation, ex.Message, effectiveActor);
            throw;
        }
    }

    public async Task<RtReceiptRecord?> GetReceiptByPaymentJournalIdAsync(string paymentJournalId)
    {
        if (string.IsNullOrWhiteSpace(paymentJournalId))
            return null;
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;
        var path = Path.Combine(PaymentIndexDir, SanitizeSegment(paymentJournalId) + ".json");
        return await ReadJsonFileAsync<RtReceiptRecord>(path);
    }

    public async Task<IReadOnlyList<RtReceiptRecord>?> ListReceiptsAsync(string? bookingId = null)
    {
        var active = await ResolveActiveAsync();
        if (active is null)
            return null;

        if (!Directory.Exists(ReceiptsDir))
            return Array.Empty<RtReceiptRecord>();

        var list = new List<RtReceiptRecord>();
        foreach (var file in Directory.EnumerateFiles(ReceiptsDir, "*.json"))
        {
            var rec = await ReadJsonFileAsync<RtReceiptRecord>(file);
            if (rec is null) continue;
            if (!string.IsNullOrWhiteSpace(bookingId) && !string.Equals(rec.BookingId, bookingId.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(rec);
        }
        return list.OrderByDescending(r => r.RecordedAtUtc).ToList();
    }

    private async Task<string?> FindCoveringFatturaPaInvoiceNumberAsync(
        SystemConfiguration config,
        string? invoiceId,
        string? bookingId,
        string? folioId)
    {
        if (!string.IsNullOrWhiteSpace(invoiceId))
        {
            var issued = await store.GetAsync<BillingIssuedSnapshotStorage>("billing_issued", invoiceId.Trim());
            if (issued is not null && IsFatturaPaInvoice(config, issued))
                return issued.Number ?? invoiceId.Trim();
            var doc = await store.GetAsync<BillingDocumentStorage>("billing_documents", invoiceId.Trim());
            if (doc is not null && string.Equals(doc.State, "issued", StringComparison.OrdinalIgnoreCase) && IsFatturaPaDocument(config, doc))
                return doc.Number ?? invoiceId.Trim();
        }

        if (string.IsNullOrWhiteSpace(bookingId) && string.IsNullOrWhiteSpace(folioId))
            return null;

        var issuedIndex = await store.GetIndexAsync("billing_issued");
        foreach (var kv in issuedIndex)
        {
            var issued = await store.GetAsync<BillingIssuedSnapshotStorage>("billing_issued", kv.Value);
            if (issued is null || !IsFatturaPaInvoice(config, issued))
                continue;

            var matchesBooking = !string.IsNullOrWhiteSpace(bookingId)
                && (string.Equals(issued.BookingId, bookingId.Trim(), StringComparison.OrdinalIgnoreCase)
                    || (issued.BookingIds?.Any(b => string.Equals(b, bookingId.Trim(), StringComparison.OrdinalIgnoreCase)) == true));
            var matchesFolio = !string.IsNullOrWhiteSpace(folioId)
                && string.Equals(issued.FolioId, folioId.Trim(), StringComparison.OrdinalIgnoreCase);

            if (matchesBooking || matchesFolio)
                return issued.Number ?? kv.Value;
        }

        return null;
    }

    private static bool IsFatturaPaInvoice(SystemConfiguration config, BillingIssuedSnapshotStorage issued)
        => !string.Equals(issued.Type, "credit_note", StringComparison.OrdinalIgnoreCase)
           && !string.Equals(issued.Type, "proforma", StringComparison.OrdinalIgnoreCase)
           && (FatturaPaRegistration.IsEnabledWithValidRegistration(config.FatturaPa)
               || config.FatturaPa?.Enabled == true);

    private static bool IsFatturaPaDocument(SystemConfiguration config, BillingDocumentStorage doc)
        => !string.Equals(doc.Type, "credit_note", StringComparison.OrdinalIgnoreCase)
           && !string.Equals(doc.Type, "proforma", StringComparison.OrdinalIgnoreCase)
           && (FatturaPaRegistration.IsEnabledWithValidRegistration(config.FatturaPa)
               || config.FatturaPa?.Enabled == true);

    private static bool IsDryRun(ItalyRtSettingsDto? rt) => rt is null || rt.DryRunOnly;

    private sealed record RtDispatchContext(
        string Operation,
        RtSaleRequest? Sale = null,
        RtAnnulmentRequest? Annulment = null,
        RtZReportRequest? ZReport = null,
        string? TenderCategory = null,
        string? Actor = null,
        bool OriginalIsNonFiscal = false);

    private sealed record RtDispatch(RtActionResponse? Immediate = null, string? RawResponse = null, bool DryRun = true);

    /// <summary>
    /// The only exit for RT commands. API, MCP, Manager CLI and UI all reach this method,
    /// which decides between dry-run, direct HTTP and browser relay.
    /// </summary>
    private async Task<RtDispatch> DispatchRtCommandAsync(
        SystemConfiguration config,
        IItalyRtPackContributor pack,
        RtDeviceCommand cmd,
        RtDispatchContext context,
        CancellationToken cancellationToken)
    {
        var rt = config.Compliance?.Italy?.Rt;
        var dryRun = IsDryRun(rt);
        SystemConfiguration? current = null;
        try
        {
            // Re-read the saved setting at dispatch time so a recent switch back to dry-run wins.
            current = await configStore.GetAsync();
        }
        catch
        {
            dryRun = true;
        }

        var currentRt = current?.Compliance?.Italy?.Rt;
        if (!ItalyComplianceRegistration.IsRtEnabled(current) || IsDryRun(currentRt))
            dryRun = true;
        else if (rt is null || currentRt is null
            || !string.Equals(rt.Brand, currentRt.Brand, StringComparison.Ordinal)
            || !string.Equals(rt.Transport, currentRt.Transport, StringComparison.Ordinal)
            || !string.Equals(rt.Host, currentRt.Host, StringComparison.Ordinal)
            || rt.Port != currentRt.Port
            || rt.UseHttps != currentRt.UseHttps
            || !string.Equals(rt.DeviceMatricola, currentRt.DeviceMatricola, StringComparison.Ordinal))
            dryRun = true;

        var brand = pack.GetRtBrand(rt?.Brand);
        var simulated = brand?.IsSimulated == true && cmd.IsSimulated;
        var readOnlyStatus = false;
        if (context.Operation == "status" && cmd.Operation == "status")
        {
            var expected = pack.BuildRtStatusCommand(config, null);
            readOnlyStatus = cmd.Brand == expected.Brand
                && cmd.HttpMethod == expected.HttpMethod
                && cmd.TargetUrl == expected.TargetUrl
                && cmd.ContentType == expected.ContentType
                && cmd.Body == expected.Body;
        }

        if (dryRun && !readOnlyStatus && !simulated)
        {
            const string note = "DRY RUN: not sent to the RT device and not handed to the browser relay. This is not a fiscal document.";
            var preview = new RtDryRunPreview(
                Label: "DRY RUN — NOT SENT",
                Brand: cmd.Brand,
                Operation: cmd.Operation,
                HttpMethod: cmd.HttpMethod,
                TargetUrl: cmd.TargetUrl,
                ContentType: cmd.ContentType,
                Body: cmd.Body);

            RtActionResponse result;
            if (context.Operation == "test-print")
            {
                result = new RtActionResponse("dry-run",
                    DeviceStatus: new RtDeviceStatusResult(cmd.Brand, rt?.Model, false, "DRY_RUN", null, rt?.DeviceMatricola,
                        true, clock.UtcNow, note),
                    Note: note, IsDryRun: true, DryRunPreview: preview);
            }
            else
            {
                result = pack.SimulateRtDryRun(config, context.Sale, context.Annulment, context.ZReport, context.TenderCategory, clock.UtcNow);
                result = result with
                {
                    Receipt = result.Receipt is null ? null : result.Receipt with { Note = note, DryRunPreview = preview },
                    ZReport = result.ZReport is null ? null : result.ZReport with { Note = note, DryRunPreview = preview },
                    Note = note,
                    IsDryRun = true,
                    DryRunPreview = preview
                };
            }

            if (result.Receipt is not null)
                await PersistReceiptAsync(result.Receipt);
            if (result.ZReport is not null)
                await PersistZReportAsync(result.ZReport);

            var entityId = result.Receipt?.ReceiptId ?? result.ZReport?.ZReportId ?? $"dry-run-{Guid.NewGuid():N}";
            await PublishEventAsync("compliance.it.rt.dry_run_simulated", "rt-dry-run", entityId, context.Actor,
                new Dictionary<string, object?>
                {
                    ["operation"] = cmd.Operation,
                    ["brand"] = cmd.Brand,
                    ["paymentJournalId"] = result.Receipt?.PaymentJournalId,
                    ["bookingId"] = result.Receipt?.BookingId,
                    ["grossAmount"] = result.Receipt?.GrossAmount,
                    ["isDryRun"] = true,
                    ["isSimulated"] = true,
                    ["transmitted"] = false
                });
            return new RtDispatch(Immediate: result, DryRun: true);
        }

        // A live annulment must never target a simulated or skipped receipt.
        if (!simulated && context.OriginalIsNonFiscal)
            throw new InvalidOperationException("The original RT receipt is simulated, dry-run, or skipped; it cannot be annulled or refunded on a real RT device.");

        if (IsBrowserRelayMode(config, cmd))
        {
            var relay = await CreateRelayAsync(context.Operation, cmd, context.Sale, context.Annulment, context.ZReport, context.TenderCategory, context.Actor);
            return new RtDispatch(Immediate: new RtActionResponse("browser-relay", Relay: relay,
                Note: $"Post {context.Operation} command from desk browser to LAN RT device and submit response to complete endpoint."), DryRun: dryRun);
        }

        var raw = await pack.ExecuteRtCommandDirectAsync(config, cmd, _http, cancellationToken);
        return new RtDispatch(RawResponse: raw, DryRun: dryRun);
    }

    private static bool IsBrowserRelayMode(SystemConfiguration config, RtDeviceCommand cmd)
    {
        var transport = (config.Compliance?.Italy?.Rt?.Transport ?? "").Trim().ToLowerInvariant();
        return transport == "browser-relay" && !cmd.IsSimulated;
    }

    private async Task<RtBrowserRelayChallenge> CreateRelayAsync(
        string operation,
        RtDeviceCommand cmd,
        RtSaleRequest? saleRequest,
        RtAnnulmentRequest? annulmentRequest,
        RtZReportRequest? zReportRequest,
        string? tenderCategory,
        string? actor)
    {
        if (!cmd.BrowserRelaySupported)
        {
            throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem("rt-device", "hotel", "system", "Browser relay", "Compliance.Italy.Rt.Transport",
                    $"RT brand '{cmd.Brand}' does not support browser-relay mode.")
            ]));
        }

        var relayId = $"relay-{Guid.NewGuid():N}";
        var expires = clock.UtcNow.AddMinutes(10);
        var pending = new PendingRtRelay(relayId, operation, cmd.Brand, saleRequest, annulmentRequest, zReportRequest, tenderCategory, actor, expires);
        Directory.CreateDirectory(RelaysDir);
        await WriteJsonFileAsync(Path.Combine(RelaysDir, relayId + ".json"), pending);

        return new RtBrowserRelayChallenge(
            RelayId: relayId,
            Operation: operation,
            Brand: cmd.Brand,
            TargetUrl: cmd.TargetUrl,
            HttpMethod: cmd.HttpMethod,
            ContentType: cmd.ContentType,
            Headers: cmd.Headers,
            Body: cmd.Body,
            ExpiresAtUtc: expires);
    }

    private readonly SemaphoreSlim _recordGate = new(1, 1);

    private async Task PersistReceiptAsync(RtReceiptRecord record)
    {
        Directory.CreateDirectory(ReceiptsDir);
        await WriteJsonFileAsync(Path.Combine(ReceiptsDir, SanitizeSegment(record.ReceiptId) + ".json"), record);
        if (!string.IsNullOrWhiteSpace(record.PaymentJournalId))
        {
            Directory.CreateDirectory(PaymentIndexDir);
            var path = Path.Combine(PaymentIndexDir, SanitizeSegment(record.PaymentJournalId) + ".json");
            await _recordGate.WaitAsync();
            try
            {
                if (record.IsDryRun || record.IsSimulated)
                {
                    var existing = await ReadJsonFileAsync<RtReceiptRecord>(path);
                    // A dry run must not replace a real fiscal receipt already attached to this payment.
                    if (existing is not null && !existing.IsSimulated && !existing.IsDryRun && !existing.Skipped)
                        return;
                }
                await WriteJsonFileAsync(path, record);
            }
            finally
            {
                _recordGate.Release();
            }
        }
    }

    private async Task PersistZReportAsync(RtZReportRecord zReport)
    {
        Directory.CreateDirectory(ZReportsDir);
        await WriteJsonFileAsync(Path.Combine(ZReportsDir, SanitizeSegment(zReport.ZReportId) + ".json"), zReport);
        await _recordGate.WaitAsync();
        try
        {
            if (zReport.IsDryRun || zReport.IsSimulated)
            {
                var existing = await ReadJsonFileAsync<RtZReportRecord>(LastZReportPath);
                if (existing is not null && !existing.IsSimulated && !existing.IsDryRun)
                    return;
            }
            await WriteJsonFileAsync(LastZReportPath, zReport);
        }
        finally
        {
            _recordGate.Release();
        }
    }

    private async Task<string?> ReadSecretPasswordAsync()
    {
        await _secretGate.WaitAsync();
        try
        {
            var file = await ReadJsonFileAsync<RtSecretFile>(SecretsPath);
            return file?.AuthPassword;
        }
        finally
        {
            _secretGate.Release();
        }
    }

    private async Task PublishReceiptEventAsync(string eventType, RtReceiptRecord record, string? actor)
    {
        await PublishEventAsync(eventType, "rt-receipt", record.ReceiptId, actor, new Dictionary<string, object?>
        {
            ["receiptId"] = record.ReceiptId,
            ["paymentJournalId"] = record.PaymentJournalId,
            ["bookingId"] = record.BookingId,
            ["brand"] = record.Brand,
            ["kind"] = record.Kind,
            ["documentNumber"] = record.DocumentNumber,
            ["zReportNumber"] = record.ZReportNumber,
            ["receiptDate"] = record.ReceiptDate.ToString("yyyy-MM-dd"),
            ["grossAmount"] = record.GrossAmount,
            ["tenderCategory"] = record.TenderCategory,
            ["isSimulated"] = record.IsSimulated,
            ["isDryRun"] = record.IsDryRun
        });
    }

    private async Task PublishZReportEventAsync(RtZReportRecord zReport, string? actor)
    {
        await PublishEventAsync("compliance.it.rt.z_report_completed", "rt-z-report", zReport.ZReportId, actor, new Dictionary<string, object?>
        {
            ["zReportId"] = zReport.ZReportId,
            ["brand"] = zReport.Brand,
            ["zReportNumber"] = zReport.ZReportNumber,
            ["closureDate"] = zReport.ClosureDate.ToString("yyyy-MM-dd"),
            ["isSimulated"] = zReport.IsSimulated,
            ["isDryRun"] = zReport.IsDryRun
        });
    }

    private async Task PublishErrorAsync(string operation, string message, string? actor)
    {
        // Never log credentials; only log operation and error message.
        logger?.LogWarning("Italy RT operation '{Operation}' failed: {Message}", operation, message);
        await PublishEventAsync("compliance.it.rt.error", "rt-device", operation, actor, new Dictionary<string, object?>
        {
            ["operation"] = operation,
            ["error"] = message
        });
    }

    private async Task PublishEventAsync(string eventType, string entityType, string entityId, string? actor, Dictionary<string, object?> payload)
    {
        if (eventService is null)
            return;
        try
        {
            await eventService.PublishAsync(eventType, "hoteldruid.compliance.it.rt", entityType, entityId, payload, actor: actor);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to publish Italy RT integration event {EventType}", eventType);
        }
    }

    private static async Task WriteJsonFileAsync<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    private static async Task<T?> ReadJsonFileAsync<T>(string path) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var json = await File.ReadAllTextAsync(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string SanitizeSegment(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(s.Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray());
    }

    private sealed class RtSecretFile
    {
        public string? AuthPassword { get; set; }
    }

    private sealed record PendingRtRelay(
        string RelayId,
        string Operation,
        string Brand,
        RtSaleRequest? SaleRequest,
        RtAnnulmentRequest? AnnulmentRequest,
        RtZReportRequest? ZReportRequest,
        string? TenderCategory,
        string? Actor,
        DateTime ExpiresAtUtc);
}

internal static class ItalyRtPackExtensions
{
    public static RtDeviceStatusResult ParseStatusResponseSafe(
        this IItalyRtPackContributor pack,
        SystemConfiguration config,
        string rawResponse,
        DateTime utcNow)
        => pack.ParseRtStatusResponse(config, rawResponse, utcNow);
}
