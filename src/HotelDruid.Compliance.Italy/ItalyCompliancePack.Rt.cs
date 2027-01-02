using HotelDruid.Compliance.Italy.Rt;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy;

public sealed partial class ItalyCompliancePack : IItalyRtPackContributor
{
    public const string EventRtReceiptIssued = "compliance.it.rt.receipt_issued";
    public const string EventRtReceiptAnnulled = "compliance.it.rt.receipt_annulled";
    public const string EventRtReceiptSkippedFatturaPa = "compliance.it.rt.receipt_skipped_fatturapa";
    public const string EventRtZReportCompleted = "compliance.it.rt.z_report_completed";
    public const string EventRtError = "compliance.it.rt.error";
    public const string EventRtDryRun = "compliance.it.rt.dry_run_simulated";

    public IReadOnlyList<ItalyRtBrandDescriptor> GetSupportedRtBrands()
        => RtDriverRegistry.AllDescriptors;

    public ItalyRtBrandDescriptor? GetRtBrand(string? brandId)
        => RtDriverRegistry.TryResolve(brandId)?.Descriptor;

    public ComplianceValidationResult ValidateRtConfiguration(SystemConfiguration config, ComplianceTaxRateTable? vatRateTable)
    {
        var rt = config.Compliance?.Italy?.Rt;
        if (rt is null || !rt.Enabled)
        {
            return new ComplianceValidationResult(false,
            [
                RtDriverHelpers.Missing("Italy RT enabled", "Compliance.Italy.Rt.Enabled",
                    "Italy Registratore Telematico (RT) device support is disabled.")
            ]);
        }

        var driver = RtDriverRegistry.TryResolve(rt.Brand);
        if (driver is null)
        {
            return new ComplianceValidationResult(false,
            [
                RtDriverHelpers.Missing("RT device brand", "Compliance.Italy.Rt.Brand",
                    $"Unknown Italy RT brand '{rt.Brand}'. Supported brands: {string.Join(", ", RtDriverRegistry.Drivers.Keys)}.")
            ]);
        }

        return driver.ValidateConfiguration(rt, vatRateTable);
    }

    public string ResolveRtTenderCategory(SystemConfiguration config, string? paymentMethod)
    {
        var rt = RequireRtSettings(config);
        return RtDriverHelpers.ResolvePayment(rt, paymentMethod).TenderCategory;
    }

    public RtDeviceCommand BuildRtSaleCommand(SystemConfiguration config, ComplianceTaxRateTable? vatRateTable, RtSaleRequest request, string? authPassword)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        var validation = driver.ValidateConfiguration(rt, vatRateTable);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        if (request.GrossAmount <= 0 && (request.Lines is null || request.Lines.Count == 0))
        {
            throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                RtDriverHelpers.Missing("Sale amount", "GrossAmount", "GrossAmount must be greater than zero.")
            ]));
        }

        var date = request.ReceiptDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var lines = RtDriverHelpers.ResolveLines(rt, vatRateTable, request.Lines, request.GrossAmount, request.VatCategoryCode, date);
        var payment = RtDriverHelpers.ResolvePayment(rt, request.PaymentMethod);
        return driver.BuildSaleCommand(rt, request, lines, payment, authPassword);
    }

    public RtDeviceCommand BuildRtAnnulmentCommand(SystemConfiguration config, ComplianceTaxRateTable? vatRateTable, RtAnnulmentRequest request, string? authPassword)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        if (!driver.Descriptor.SupportsRefundsAndAnnulments)
            return driver.BuildAnnulmentCommand(rt, request, Array.Empty<RtResolvedLine>(), new RtResolvedPayment("", "cash", "", "", ""), authPassword);

        var validation = driver.ValidateConfiguration(rt, vatRateTable);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var lines = RtDriverHelpers.ResolveLines(rt, vatRateTable, request.Lines, request.GrossAmount, request.VatCategoryCode, date);
        var payment = RtDriverHelpers.ResolvePayment(rt, request.PaymentMethod);
        return driver.BuildAnnulmentCommand(rt, request, lines, payment, authPassword);
    }

    public RtDeviceCommand BuildRtZReportCommand(SystemConfiguration config, RtZReportRequest request, string? authPassword)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        var validation = driver.ValidateConfiguration(rt, null);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        return driver.BuildZReportCommand(rt, request, authPassword);
    }

    public RtDeviceCommand BuildRtStatusCommand(SystemConfiguration config, string? authPassword)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        var validation = driver.ValidateConfiguration(rt, null);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        return driver.BuildStatusCommand(rt, authPassword);
    }

    public RtDeviceCommand BuildRtTestPrintCommand(SystemConfiguration config, string? authPassword)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        var validation = driver.ValidateConfiguration(rt, null);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        return driver.BuildTestPrintCommand(rt, authPassword);
    }

    public RtReceiptRecord ParseRtSaleResponse(SystemConfiguration config, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        return driver.ParseSaleResponse(rt, request, tenderCategory, rawResponse, utcNow);
    }

    public RtReceiptRecord ParseRtAnnulmentResponse(SystemConfiguration config, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        return driver.ParseAnnulmentResponse(rt, request, tenderCategory, rawResponse, utcNow);
    }

    public RtZReportRecord ParseRtZReportResponse(SystemConfiguration config, RtZReportRequest request, string rawResponse, DateTime utcNow)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        return driver.ParseZReportResponse(rt, request, rawResponse, utcNow);
    }

    public RtDeviceStatusResult ParseRtStatusResponse(SystemConfiguration config, string rawResponse, DateTime utcNow)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        return driver.ParseStatusResponse(rt, rawResponse, utcNow);
    }

    public Task<string> ExecuteRtCommandDirectAsync(SystemConfiguration config, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default)
    {
        var rt = RequireRtSettings(config);
        var driver = RtDriverRegistry.ResolveOrThrow(rt.Brand);
        // Defense in depth: even a direct caller of the pack cannot transmit in dry-run.
        if (rt.DryRunOnly && !driver.Descriptor.IsSimulated && !IsVerifiedStatus(driver, rt, command))
            throw new InvalidOperationException("Italy RT dry-run mode is on; the command was not sent to the device.");
        return driver.ExecuteDirectAsync(rt, command, httpClient, cancellationToken);
    }

    private static bool IsVerifiedStatus(IRtDeviceDriver driver, ItalyRtSettingsDto rt, RtDeviceCommand command)
    {
        if (command.Operation != "status")
            return false;
        var status = driver.BuildStatusCommand(rt, null);
        return command.Operation == status.Operation
            && command.Brand == status.Brand
            && command.HttpMethod == status.HttpMethod
            && command.TargetUrl == status.TargetUrl
            && command.ContentType == status.ContentType
            && command.Body == status.Body;
    }

    public RtActionResponse SimulateRtDryRun(SystemConfiguration config, RtSaleRequest? sale, RtAnnulmentRequest? annulment, RtZReportRequest? zReport, string? tenderCategory, DateTime utcNow)
    {
        var rt = RequireRtSettings(config);
        var simulator = new SimulatorRtDriver();
        var tender = tenderCategory ?? "";
        var payment = new RtResolvedPayment(sale?.PaymentMethod ?? annulment?.PaymentMethod ?? "", tender, "", "", "");
        const string note = "DRY RUN: not sent to the RT device. This is not a fiscal document.";

        if (sale is not null)
        {
            var sim = simulator.BuildSaleCommand(rt, sale, [], payment, null);
            var rec = simulator.ParseSaleResponse(rt, sale, tender, sim.SimulatedRawResponse!, utcNow);
            return new RtActionResponse("dry-run", Receipt: rec with
            {
                ReceiptId = $"dry-run-rt-{Guid.NewGuid():N}",
                Brand = RtDriverRegistry.ResolveOrThrow(rt.Brand).Descriptor.BrandId,
                Model = rt.Model,
                Status = "dry-run",
                Note = note,
                IsDryRun = true
            }, Note: note, IsDryRun: true);
        }
        if (annulment is not null)
        {
            var sim = simulator.BuildAnnulmentCommand(rt, annulment, [], payment, null);
            var rec = simulator.ParseAnnulmentResponse(rt, annulment, tender, sim.SimulatedRawResponse!, utcNow);
            return new RtActionResponse("dry-run", Receipt: rec with
            {
                ReceiptId = $"dry-run-rt-{Guid.NewGuid():N}",
                Brand = RtDriverRegistry.ResolveOrThrow(rt.Brand).Descriptor.BrandId,
                Model = rt.Model,
                Status = "dry-run",
                Note = note,
                IsDryRun = true
            }, Note: note, IsDryRun: true);
        }
        if (zReport is not null)
        {
            var request = zReport.ClosureDate is null ? zReport with { ClosureDate = DateOnly.FromDateTime(utcNow) } : zReport;
            var sim = simulator.BuildZReportCommand(rt, request, null);
            var rec = simulator.ParseZReportResponse(rt, request, sim.SimulatedRawResponse!, utcNow);
            return new RtActionResponse("dry-run", ZReport: rec with
            {
                ZReportId = $"dry-run-z-{Guid.NewGuid():N}",
                Brand = RtDriverRegistry.ResolveOrThrow(rt.Brand).Descriptor.BrandId,
                Model = rt.Model,
                Note = note,
                IsDryRun = true
            }, Note: note, IsDryRun: true);
        }
        throw new InvalidOperationException("Unknown Italy RT dry-run operation.");
    }

    private static ItalyRtSettingsDto RequireRtSettings(SystemConfiguration config)
    {
        var rt = config.Compliance?.Italy?.Rt;
        if (rt is null || !rt.Enabled)
        {
            throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                RtDriverHelpers.Missing("Italy RT enabled", "Compliance.Italy.Rt.Enabled",
                    "Italy Registratore Telematico (RT) device support is disabled.")
            ]));
        }
        return rt;
    }

    private IReadOnlyList<McpToolDefinition> GetRtMcpTools(SystemConfiguration? config)
    {
        if (!ItalyComplianceRegistration.IsRtEnabled(config))
            return Array.Empty<McpToolDefinition>();

        return
        [
            new McpToolDefinition(
                Name: "compliance_it_rt_status",
                Title: "Get Italy RT device status and supported brands",
                Description: "Returns Italy Registratore Telematico (RT) configuration readiness, active brand/transport, last device status, last Z-report, and supported RT brands.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/it/rt/status",
                Parameters: Array.Empty<McpToolParameter>(),
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

new McpToolDefinition(
                Name: "compliance_it_rt_update_credentials",
                Title: "Update Italy RT device Basic Auth password",
                Description: "Stores or clears the optional HTTP Basic Auth password for an Italy RT device in the dedicated secrets file (never logged or returned).",
                HttpMethod: "PUT",
                RouteTemplate: "/api/compliance/it/rt/credentials",
                Parameters: Array.Empty<McpToolParameter>(),
                HasBody: true,
                BodyDescription: "password (empty string clears, null leaves unchanged).",
                BodyProperties: [new("password", "string", false)],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_probe",
                Title: "Probe Italy RT device status",
                Description: "Queries live status of the configured Italy RT device (or returns a browser-relay command in browser-relay mode). This read-only query is also allowed in dry-run mode.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/it/rt/probe",
                Parameters: Array.Empty<McpToolParameter>(),
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_list_receipts",
                Title: "List Italy RT receipt records",
                Description: "Lists stored Italy RT documento commerciale, annulment, and FatturaPA-skip records (optionally filtered by bookingId).",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/it/rt/receipts",
                Parameters:
                [
                    new("bookingId", "query", "string", false, "Optional booking id filter.")
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_get_payment_receipt",
                Title: "Get Italy RT receipt attached to a payment record",
                Description: "Returns the Italy RT documento commerciale number, Z-report number, and date stored for a payment journal id.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/it/rt/receipts/by-payment/{paymentJournalId}",
                Parameters:
                [
                    new("paymentJournalId", "route", "string", true, "Payment journal id.")
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_issue_receipt",
                Title: "Issue Italy RT documento commerciale",
                Description: "Issues a fiscal documento commerciale on the configured Italy RT device for a cash/card folio payment (skips automatically if covered by FatturaPA; returns a browser-relay command when transport is browser-relay). In dry-run mode (the default), the command is simulated and a preview is returned; nothing is sent to the device or the browser relay.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/it/rt/receipts",
                Parameters: Array.Empty<McpToolParameter>(),
                HasBody: true,
                BodyDescription: "paymentJournalId, bookingId, folioId, invoiceId, paymentMethod, grossAmount, receiptDate, vatCategoryCode, and optional lines.",
                BodyProperties:
                [
                    new("paymentJournalId", "string", false),
                    new("bookingId", "string", false),
                    new("folioId", "string", false),
                    new("invoiceId", "string", false),
                    new("paymentMethod", "string", true),
                    new("grossAmount", "number", true),
                    new("receiptDate", "string", false),
                    new("vatCategoryCode", "string", false)
                ],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_annul_receipt",
                Title: "Annul or refund an Italy RT documento commerciale",
                Description: "Issues an annulment (annullo) or refund (reso) referencing an original Italy RT documento commerciale (originalPaymentJournalId or originalDocumentNumber + originalZReportNumber + originalReceiptDate). In dry-run mode (the default), the command is simulated and a preview is returned; nothing is sent to the device or the browser relay.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/it/rt/annulments",
                Parameters: Array.Empty<McpToolParameter>(),
                HasBody: true,
                BodyDescription: "refundPaymentJournalId, originalPaymentJournalId, originalDocumentNumber, originalZReportNumber, originalReceiptDate, kind ('annulment' or 'refund'), bookingId, paymentMethod, grossAmount.",
                BodyProperties:
                [
                    new("refundPaymentJournalId", "string", false),
                    new("originalPaymentJournalId", "string", false),
                    new("originalDocumentNumber", "string", false),
                    new("originalZReportNumber", "string", false),
                    new("originalReceiptDate", "string", false),
                    new("kind", "string", false),
                    new("bookingId", "string", false),
                    new("paymentMethod", "string", true),
                    new("grossAmount", "number", true)
                ],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_z_report",
                Title: "Run Italy RT daily closure (Z-report)",
                Description: "Triggers a one-shot daily Z-report closure on the configured Italy RT device (or returns a browser-relay command in browser-relay mode). The RT transmits daily corrispettivi directly to Agenzia delle Entrate. In dry-run mode (the default), the closure is simulated and nothing is sent.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/it/rt/z-report",
                Parameters: Array.Empty<McpToolParameter>(),
                HasBody: true,
                BodyDescription: "Optional closureDate (yyyy-MM-dd).",
                BodyProperties:
                [
                    new("closureDate", "string", false)
                ],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_test_print",
                Title: "Send Italy RT non-fiscal test print",
                Description: "Sends a non-fiscal test print to the configured Italy RT device (or returns a browser-relay command in browser-relay mode). In dry-run mode (the default), a preview is returned and the device does not print.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/it/rt/test-print",
                Parameters: Array.Empty<McpToolParameter>(),
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_rt_complete_relay",
                Title: "Complete Italy RT browser-relay command",
                Description: "Validates and stores the raw XML response posted back by the desk browser after sending an RT command over the hotel LAN.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/it/rt/relay/{relayId}/complete",
                Parameters:
                [
                    new("relayId", "route", "string", true, "Pending browser relay id returned by an RT command endpoint.")
                ],
                HasBody: true,
                BodyDescription: "rawResponse (XML string returned by the RT device) and optional httpStatus.",
                BodyProperties:
                [
                    new("rawResponse", "string", true),
                    new("httpStatus", "integer", false)
                ],
                AddOnId: PackId)
        ];
    }

    private IReadOnlyList<EventTypeDescriptor> GetRtEventTypes(SystemConfiguration? config)
    {
        if (!ItalyComplianceRegistration.IsRtEnabled(config))
            return Array.Empty<EventTypeDescriptor>();

        return
        [
            new(EventRtReceiptIssued, "compliance", "Emitted when an Italy RT documento commerciale is issued for a cash or electronic payment.", PackId),
            new(EventRtReceiptAnnulled, "compliance", "Emitted when an Italy RT annulment or refund referencing an original documento commerciale is issued.", PackId),
            new(EventRtReceiptSkippedFatturaPa, "compliance", "Emitted when an RT receipt is skipped because the sale is already covered by a FatturaPA e-invoice.", PackId),
            new(EventRtZReportCompleted, "compliance", "Emitted when a one-shot Italy RT daily closure (Z-report) completes.", PackId),
            new(EventRtDryRun, "compliance", "Emitted when an Italy RT command is simulated in dry-run mode and not sent to a real device.", PackId),
            new(EventRtError, "compliance", "Emitted when an Italy RT device command fails or is rejected by the device.", PackId)
        ];
    }
}
