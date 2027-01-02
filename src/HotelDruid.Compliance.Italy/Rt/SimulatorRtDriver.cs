using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy.Rt;

/// <summary>
/// Default dry-run RT simulator. Never makes network calls, never claims AdE RT certification,
/// and returns deterministic simulated document numbers and Z-report numbers.
/// </summary>
public sealed class SimulatorRtDriver : IRtDeviceDriver
{
    public ItalyRtBrandDescriptor Descriptor { get; } = new(
        BrandId: RtDriverRegistry.SimulatorBrand,
        DisplayName: "Dry-Run RT Simulator (default, non-certified)",
        SupportedModels: ["Simulator-DryRun"],
        Transport: "simulator",
        BrowserRelaySupported: false,
        SpecVerified: true,
        SpecStatus: "simulator",
        SupportsRefundsAndAnnulments: true,
        IsSimulated: true,
        SupportsBasicAuth: false,
        OfficialSpecUrl: null,
        Notes: "Default dry-run simulator for testing and training. Live B2C receipts require a certified Registratore Telematico.");

    public ComplianceValidationResult ValidateConfiguration(ItalyRtSettingsDto settings, ComplianceTaxRateTable? vatRateTable)
    {
        var missing = new List<ComplianceMissingItem>();
        RtDriverHelpers.ValidateMappings(settings, vatRateTable, missing);
        return missing.Count == 0 ? ComplianceValidationResult.Valid() : new ComplianceValidationResult(false, missing);
    }

    public RtDeviceCommand BuildSaleCommand(
        ItalyRtSettingsDto settings,
        RtSaleRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword)
    {
        var date = request.ReceiptDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var gross = lines.Sum(l => l.LineGrossTotal);
        var seq = DeterministicSequence($"sale|{request.PaymentJournalId}|{request.BookingId}|{date:yyyyMMdd}|{gross.ToString("F2", CultureInfo.InvariantCulture)}");
        var zNum = DeterministicZNumber(date);
        var payload = JsonSerializer.Serialize(new
        {
            simulated = true,
            operation = "sale",
            date = date.ToString("yyyy-MM-dd"),
            paymentMethod = payment.PaymentMethod,
            tenderCategory = payment.TenderCategory,
            grossTotal = gross,
            lines = lines.Select(l => new { l.Description, l.Quantity, l.UnitGrossPrice, l.DepartmentNumber, l.VatRatePercent })
        });
        var simResp = JsonSerializer.Serialize(new
        {
            success = true,
            documentNumber = seq.ToString("D4", CultureInfo.InvariantCulture),
            zReportNumber = zNum.ToString("D4", CultureInfo.InvariantCulture),
            receiptDate = date.ToString("yyyy-MM-dd")
        });
        return new RtDeviceCommand(Descriptor.BrandId, "sale", "SIMULATED", "simulator://rt/sale", "application/json",
            new Dictionary<string, string>(), payload, false, true, simResp);
    }

    public RtDeviceCommand BuildAnnulmentCommand(
        ItalyRtSettingsDto settings,
        RtAnnulmentRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword)
    {
        ValidateOriginalReference(request);
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var kind = string.Equals(request.Kind, "refund", StringComparison.OrdinalIgnoreCase) ? "refund" : "annulment";
        var seq = DeterministicSequence($"{kind}|{request.OriginalDocumentNumber}|{request.OriginalZReportNumber}|{request.GrossAmount.ToString("F2", CultureInfo.InvariantCulture)}");
        var zNum = DeterministicZNumber(date);
        var payload = JsonSerializer.Serialize(new
        {
            simulated = true,
            operation = kind,
            originalDocumentNumber = request.OriginalDocumentNumber,
            originalZReportNumber = request.OriginalZReportNumber,
            originalReceiptDate = request.OriginalReceiptDate?.ToString("yyyy-MM-dd"),
            tenderCategory = payment.TenderCategory,
            grossTotal = lines.Sum(l => l.LineGrossTotal)
        });
        var simResp = JsonSerializer.Serialize(new
        {
            success = true,
            documentNumber = seq.ToString("D4", CultureInfo.InvariantCulture),
            zReportNumber = zNum.ToString("D4", CultureInfo.InvariantCulture),
            receiptDate = date.ToString("yyyy-MM-dd")
        });
        return new RtDeviceCommand(Descriptor.BrandId, kind, "SIMULATED", $"simulator://rt/{kind}", "application/json",
            new Dictionary<string, string>(), payload, false, true, simResp);
    }

    public RtDeviceCommand BuildZReportCommand(ItalyRtSettingsDto settings, RtZReportRequest request, string? authPassword)
    {
        var date = request.ClosureDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var zNum = DeterministicZNumber(date);
        var payload = JsonSerializer.Serialize(new { simulated = true, operation = "z-report", closureDate = date.ToString("yyyy-MM-dd") });
        var simResp = JsonSerializer.Serialize(new
        {
            success = true,
            zReportNumber = zNum.ToString("D4", CultureInfo.InvariantCulture),
            closureDate = date.ToString("yyyy-MM-dd")
        });
        return new RtDeviceCommand(Descriptor.BrandId, "z-report", "SIMULATED", "simulator://rt/z-report", "application/json",
            new Dictionary<string, string>(), payload, false, true, simResp);
    }

    public RtDeviceCommand BuildStatusCommand(ItalyRtSettingsDto settings, string? authPassword)
    {
        var simResp = JsonSerializer.Serialize(new { success = true, online = true, printerStatus = "SIMULATED_READY", fiscalMemoryStatus = "OK" });
        return new RtDeviceCommand(Descriptor.BrandId, "status", "SIMULATED", "simulator://rt/status", "application/json",
            new Dictionary<string, string>(), "{}", false, true, simResp);
    }

    public RtDeviceCommand BuildTestPrintCommand(ItalyRtSettingsDto settings, string? authPassword)
    {
        var simResp = JsonSerializer.Serialize(new { success = true, online = true, printerStatus = "SIMULATED_TEST_PRINT_OK", fiscalMemoryStatus = "OK" });
        return new RtDeviceCommand(Descriptor.BrandId, "test-print", "SIMULATED", "simulator://rt/test-print", "application/json",
            new Dictionary<string, string>(), """{"text":"HotelDruid RT Test Print"}""", false, true, simResp);
    }

    public RtReceiptRecord ParseSaleResponse(ItalyRtSettingsDto settings, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        using var doc = JsonDocument.Parse(rawResponse);
        var root = doc.RootElement;
        var docNum = root.GetProperty("documentNumber").GetString();
        var zNum = root.GetProperty("zReportNumber").GetString();
        var date = RtDriverHelpers.ParseFlexibleDate(root.GetProperty("receiptDate").GetString()) ?? request.ReceiptDate ?? DateOnly.FromDateTime(utcNow);
        return new RtReceiptRecord(
            ReceiptId: $"sim-rt-{Guid.NewGuid():N}",
            PaymentJournalId: request.PaymentJournalId,
            BookingId: request.BookingId,
            FolioId: request.FolioId,
            Kind: "sale",
            Brand: Descriptor.BrandId,
            Model: settings.Model ?? "Simulator-DryRun",
            DeviceMatricola: settings.DeviceMatricola,
            DocumentNumber: docNum,
            ZReportNumber: zNum,
            ReceiptDate: date,
            GrossAmount: request.GrossAmount,
            PaymentMethod: request.PaymentMethod,
            TenderCategory: tenderCategory,
            OriginalDocumentNumber: null,
            OriginalZReportNumber: null,
            OriginalReceiptDate: null,
            IsSimulated: true,
            Skipped: false,
            SkipReason: null,
            Status: "simulated",
            RecordedAtUtc: utcNow,
            Note: "Simulated dry-run documento commerciale only (not transmitted to Agenzia delle Entrate).");
    }

    public RtReceiptRecord ParseAnnulmentResponse(ItalyRtSettingsDto settings, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        using var doc = JsonDocument.Parse(rawResponse);
        var root = doc.RootElement;
        var docNum = root.GetProperty("documentNumber").GetString();
        var zNum = root.GetProperty("zReportNumber").GetString();
        var date = RtDriverHelpers.ParseFlexibleDate(root.GetProperty("receiptDate").GetString()) ?? DateOnly.FromDateTime(utcNow);
        var kind = string.Equals(request.Kind, "refund", StringComparison.OrdinalIgnoreCase) ? "refund" : "annulment";
        return new RtReceiptRecord(
            ReceiptId: $"sim-rt-{Guid.NewGuid():N}",
            PaymentJournalId: request.RefundPaymentJournalId,
            BookingId: request.BookingId,
            FolioId: null,
            Kind: kind,
            Brand: Descriptor.BrandId,
            Model: settings.Model ?? "Simulator-DryRun",
            DeviceMatricola: settings.DeviceMatricola,
            DocumentNumber: docNum,
            ZReportNumber: zNum,
            ReceiptDate: date,
            GrossAmount: request.GrossAmount,
            PaymentMethod: request.PaymentMethod,
            TenderCategory: tenderCategory,
            OriginalDocumentNumber: request.OriginalDocumentNumber,
            OriginalZReportNumber: request.OriginalZReportNumber,
            OriginalReceiptDate: request.OriginalReceiptDate,
            IsSimulated: true,
            Skipped: false,
            SkipReason: null,
            Status: "simulated",
            RecordedAtUtc: utcNow,
            Note: $"Simulated dry-run {kind} referencing documento {request.OriginalZReportNumber}-{request.OriginalDocumentNumber}.");
    }

    public RtZReportRecord ParseZReportResponse(ItalyRtSettingsDto settings, RtZReportRequest request, string rawResponse, DateTime utcNow)
    {
        using var doc = JsonDocument.Parse(rawResponse);
        var root = doc.RootElement;
        var zNum = root.GetProperty("zReportNumber").GetString();
        var date = RtDriverHelpers.ParseFlexibleDate(root.GetProperty("closureDate").GetString()) ?? request.ClosureDate ?? DateOnly.FromDateTime(utcNow);
        return new RtZReportRecord(
            ZReportId: $"sim-z-{Guid.NewGuid():N}",
            Brand: Descriptor.BrandId,
            Model: settings.Model ?? "Simulator-DryRun",
            DeviceMatricola: settings.DeviceMatricola,
            ZReportNumber: zNum,
            ClosureDate: date,
            DocumentCount: null,
            CashTotal: null,
            ElectronicTotal: null,
            GrossTotal: null,
            IsSimulated: true,
            ExecutedAtUtc: utcNow,
            RawSummary: "SIMULATED_Z_REPORT",
            Note: "Simulated dry-run daily closure only.");
    }

    public RtDeviceStatusResult ParseStatusResponse(ItalyRtSettingsDto settings, string rawResponse, DateTime utcNow)
    {
        using var doc = JsonDocument.Parse(rawResponse);
        var root = doc.RootElement;
        return new RtDeviceStatusResult(
            Brand: Descriptor.BrandId,
            Model: settings.Model ?? "Simulator-DryRun",
            Online: root.TryGetProperty("online", out var o) && o.GetBoolean(),
            PrinterStatus: root.TryGetProperty("printerStatus", out var p) ? p.GetString() ?? "SIMULATED_READY" : "SIMULATED_READY",
            FiscalMemoryStatus: root.TryGetProperty("fiscalMemoryStatus", out var f) ? f.GetString() : "OK",
            DeviceMatricola: settings.DeviceMatricola,
            IsSimulated: true,
            CheckedAtUtc: utcNow,
            Note: "Dry-run simulator active.");
    }

    public Task<string> ExecuteDirectAsync(ItalyRtSettingsDto settings, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default)
        => Task.FromResult(command.SimulatedRawResponse ?? """{"success":true}""");

    internal static void ValidateOriginalReference(RtAnnulmentRequest request)
    {
        var missing = new List<ComplianceMissingItem>();
        if (string.IsNullOrWhiteSpace(request.OriginalDocumentNumber))
            missing.Add(RtDriverHelpers.Missing("Original RT document number", "OriginalDocumentNumber", "Annulment/refund must reference the original documento commerciale number."));
        if (string.IsNullOrWhiteSpace(request.OriginalZReportNumber))
            missing.Add(RtDriverHelpers.Missing("Original RT Z-report number", "OriginalZReportNumber", "Annulment/refund must reference the original Z-report number."));
        if (request.OriginalReceiptDate is null)
            missing.Add(RtDriverHelpers.Missing("Original RT receipt date", "OriginalReceiptDate", "Annulment/refund must reference the original receipt date."));
        if (missing.Count > 0)
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));
    }

    private static int DeterministicSequence(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return (BitConverter.ToUInt16(hash, 0) % 8999) + 1;
    }

    private static int DeterministicZNumber(DateOnly date)
        => ((date.Year - 2020) * 366 + date.DayOfYear) % 9999 + 1;
}
