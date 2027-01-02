using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

/// <summary>
/// Per-hotel Registratore Telematico (RT) device configuration for the Italy compliance add-on.
/// All RT drivers live strictly inside HotelDruid.Compliance.Italy and stay inactive until both
/// the Italy compliance pack and Rt.Enabled are true.
/// Empty is empty: no placeholder hosts, matricolas, or credentials are injected.
/// Optional HTTP Basic Auth password is stored separately in rt-secrets.json (never here, never logged).
/// </summary>
public sealed class ItalyRtSettingsDto
{
    public bool Enabled { get; set; }

    /// <summary>RT brand id: "simulator" (default), "epson", "custom", "rch", "ditron", or "olivetti".</summary>
    public string? Brand { get; set; } = "simulator";

    /// <summary>Hardware model name (e.g. "FP-81 II RT", "FP-90III RT", "K3 F RT", "Print!F").</summary>
    public string? Model { get; set; }

    /// <summary>Transport mode: "simulator" (default), "direct-http", or "browser-relay".</summary>
    public string? Transport { get; set; } = "simulator";

    /// <summary>LAN IP address or hostname of the RT device (required for non-simulator HTTP drivers).</summary>
    public string? Host { get; set; }

    /// <summary>TCP port of the RT device (e.g. 80 or 443; required for non-simulator HTTP drivers).</summary>
    public int? Port { get; set; }

    /// <summary>Use HTTPS instead of HTTP when contacting the RT device.</summary>
    public bool UseHttps { get; set; }

    /// <summary>Certified RT device serial / matricola registered on Agenzia delle Entrate (required for real devices and annulments).</summary>
    public string? DeviceMatricola { get; set; }

    /// <summary>Cashier / operator code sent to the RT device (e.g. "1").</summary>
    public string? OperatorCode { get; set; } = "1";

    /// <summary>Dry-run stays on by default until a live hotel explicitly enables live fiscal transmission.</summary>
    [JsonConverter(typeof(ItalyRtDryRunJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool DryRunOnly { get; set; } = true;

    /// <summary>Optional HTTP Basic Auth username (e.g. Custom RT). Password is stored separately in secrets and never returned or logged.</summary>
    public string? AuthUsername { get; set; }

    /// <summary>Mapping from VAT category/rate (resolved from runtime IT.json#it-vat rate table) to RT department (Reparto 1..99).</summary>
    public List<ItalyRtDepartmentMappingDto>? DepartmentMappings { get; set; }

    /// <summary>Mapping from HotelDruid payment methods to cash vs electronic tender (L. 207/2024 / Provv. 424470/2025 RT-POS pairing).</summary>
    public List<ItalyRtPaymentMappingDto>? PaymentMappings { get; set; }
}

public sealed class ItalyRtDepartmentMappingDto
{
    /// <summary>VAT category code in IT.json#it-vat (e.g. "accommodation", "standard", "exempt").</summary>
    public string? VatCategoryCode { get; set; }

    /// <summary>Optional explicit VAT rate percent (resolved from IT.json#it-vat when null).</summary>
    public decimal? VatRatePercent { get; set; }

    /// <summary>RT department number (Reparto, typically 1..99).</summary>
    public int DepartmentNumber { get; set; }

    /// <summary>Optional human-readable label for the department.</summary>
    public string? Description { get; set; }
}

public sealed class ItalyRtPaymentMappingDto
{
    /// <summary>HotelDruid payment method key (e.g. "cash", "card", "pos", "bancomat").</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>Must be "cash" or "electronic" so the RT splits cash and electronic totals for L. 207/2024 RT-POS pairing.</summary>
    public string? TenderCategory { get; set; }

    /// <summary>Brand-specific payment type code (e.g. Epson/Custom: "0" cash, "2" electronic; RCH: "1" cash, "4" electronic).</summary>
    public string? DevicePaymentType { get; set; }

    /// <summary>Optional brand-specific payment index (e.g. "0" or "1").</summary>
    public string? DevicePaymentIndex { get; set; }

    /// <summary>Label printed on the documento commerciale (e.g. "CONTANTI", "CARTA").</summary>
    public string? Label { get; set; }
}

public sealed record ItalyRtBrandDescriptor(
    string BrandId,
    string DisplayName,
    IReadOnlyList<string> SupportedModels,
    string Transport,
    bool BrowserRelaySupported,
    bool SpecVerified,
    string SpecStatus,
    bool SupportsRefundsAndAnnulments,
    bool IsSimulated,
    bool SupportsBasicAuth,
    string? OfficialSpecUrl,
    string Notes);

public sealed record RtDeviceCommand(
    string Brand,
    string Operation,
    string HttpMethod,
    string TargetUrl,
    string ContentType,
    IReadOnlyDictionary<string, string> Headers,
    string Body,
    bool BrowserRelaySupported,
    bool IsSimulated,
    string? SimulatedRawResponse = null);

public sealed record RtSaleLineItem(
    string Description,
    decimal Quantity,
    decimal UnitGrossPrice,
    string? VatCategoryCode = null,
    decimal? VatRatePercent = null);

public sealed record RtSaleRequest(
    string? PaymentJournalId,
    string? BookingId,
    string? FolioId,
    string? InvoiceId,
    string? PaymentMethod,
    decimal GrossAmount,
    DateOnly? ReceiptDate = null,
    IReadOnlyList<RtSaleLineItem>? Lines = null,
    string? VatCategoryCode = null);

public sealed record RtAnnulmentRequest(
    string? RefundPaymentJournalId,
    string? OriginalPaymentJournalId,
    string? OriginalDocumentNumber,
    string? OriginalZReportNumber,
    DateOnly? OriginalReceiptDate,
    string? OriginalDeviceMatricola,
    string? Kind,
    string? BookingId,
    string? PaymentMethod,
    decimal GrossAmount,
    IReadOnlyList<RtSaleLineItem>? Lines = null,
    string? VatCategoryCode = null);

public sealed record RtZReportRequest(
    DateOnly? ClosureDate = null);

public sealed record RtReceiptRecord(
    string ReceiptId,
    string? PaymentJournalId,
    string? BookingId,
    string? FolioId,
    string Kind,
    string Brand,
    string? Model,
    string? DeviceMatricola,
    string? DocumentNumber,
    string? ZReportNumber,
    DateOnly ReceiptDate,
    decimal GrossAmount,
    string? PaymentMethod,
    string TenderCategory,
    string? OriginalDocumentNumber,
    string? OriginalZReportNumber,
    DateOnly? OriginalReceiptDate,
    bool IsSimulated,
    bool Skipped,
    string? SkipReason,
    string Status,
    DateTime RecordedAtUtc,
    string? Note,
    bool IsDryRun = false,
    RtDryRunPreview? DryRunPreview = null);

public sealed record RtZReportRecord(
    string ZReportId,
    string Brand,
    string? Model,
    string? DeviceMatricola,
    string? ZReportNumber,
    DateOnly ClosureDate,
    int? DocumentCount,
    decimal? CashTotal,
    decimal? ElectronicTotal,
    decimal? GrossTotal,
    bool IsSimulated,
    DateTime ExecutedAtUtc,
    string? RawSummary,
    string? Note,
    bool IsDryRun = false,
    RtDryRunPreview? DryRunPreview = null);

public sealed record RtDeviceStatusResult(
    string Brand,
    string? Model,
    bool Online,
    string PrinterStatus,
    string? FiscalMemoryStatus,
    string? DeviceMatricola,
    bool IsSimulated,
    DateTime CheckedAtUtc,
    string? Note);

public sealed record RtBrowserRelayChallenge(
    string RelayId,
    string Operation,
    string Brand,
    string TargetUrl,
    string HttpMethod,
    string ContentType,
    IReadOnlyDictionary<string, string> Headers,
    string Body,
    DateTime ExpiresAtUtc);

public sealed record RtBrowserRelayCompleteRequest(
    string RawResponse,
    int? HttpStatus = null);

public sealed record RtActionResponse(
    string Mode,
    RtReceiptRecord? Receipt = null,
    RtZReportRecord? ZReport = null,
    RtDeviceStatusResult? DeviceStatus = null,
    RtBrowserRelayChallenge? Relay = null,
    string? Note = null,
    bool IsDryRun = false,
    RtDryRunPreview? DryRunPreview = null);

/// <summary>Non-executable preview of the payload a driver would send. Credentials are never included.</summary>
public sealed record RtDryRunPreview(
    string Label,
    string Brand,
    string Operation,
    string HttpMethod,
    string TargetUrl,
    string ContentType,
    string Body);

/// <summary>Only the JSON boolean false enables live transmission; every other value means dry-run.</summary>
public sealed class ItalyRtDryRunJsonConverter : JsonConverter<bool>
{
    public override bool HandleNull => true;

    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.False)
            return false;
        reader.Skip();
        return true;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
        => writer.WriteBooleanValue(value);
}

public sealed record RtStatusSummaryDto(
    bool PackEnabled,
    bool RtEnabled,
    string? Brand,
    string? Model,
    string? Transport,
    bool BrowserRelaySupported,
    bool SpecVerified,
    bool DryRunOnly,
    bool HasAuthPassword,
    IReadOnlyList<ComplianceMissingItem> ValidationErrors,
    RtDeviceStatusResult? LastStatus,
    RtZReportRecord? LastZReport,
    IReadOnlyList<ItalyRtBrandDescriptor> SupportedBrands);

public sealed record RtCredentialsUpdateRequest(
    string? Password);

/// <summary>
/// Thrown when an RT operation is not supported by the selected brand (e.g. RCH annulment, Ditron/Olivetti stubs).
/// </summary>
public sealed class RtOperationNotSupportedException(string brand, string operation, string message)
    : InvalidOperationException(message)
{
    public string Brand { get; } = brand;
    public string Operation { get; } = operation;
}

/// <summary>
/// Optional interface implemented by the Italy compliance pack so HotelDruid.Api can invoke RT device
/// drivers lazily through CountryComplianceLoader without taking a compile-time dependency on the pack.
/// </summary>
public interface IItalyRtPackContributor
{
    IReadOnlyList<ItalyRtBrandDescriptor> GetSupportedRtBrands();
    ItalyRtBrandDescriptor? GetRtBrand(string? brandId);
    ComplianceValidationResult ValidateRtConfiguration(SystemConfiguration config, ComplianceTaxRateTable? vatRateTable);
    string ResolveRtTenderCategory(SystemConfiguration config, string? paymentMethod);
    RtDeviceCommand BuildRtSaleCommand(SystemConfiguration config, ComplianceTaxRateTable? vatRateTable, RtSaleRequest request, string? authPassword);
    RtDeviceCommand BuildRtAnnulmentCommand(SystemConfiguration config, ComplianceTaxRateTable? vatRateTable, RtAnnulmentRequest request, string? authPassword);
    RtDeviceCommand BuildRtZReportCommand(SystemConfiguration config, RtZReportRequest request, string? authPassword);
    RtDeviceCommand BuildRtStatusCommand(SystemConfiguration config, string? authPassword);
    RtDeviceCommand BuildRtTestPrintCommand(SystemConfiguration config, string? authPassword);
    RtReceiptRecord ParseRtSaleResponse(SystemConfiguration config, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow);
    RtReceiptRecord ParseRtAnnulmentResponse(SystemConfiguration config, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow);
    RtZReportRecord ParseRtZReportResponse(SystemConfiguration config, RtZReportRequest request, string rawResponse, DateTime utcNow);
    RtDeviceStatusResult ParseRtStatusResponse(SystemConfiguration config, string rawResponse, DateTime utcNow);
    Task<string> ExecuteRtCommandDirectAsync(SystemConfiguration config, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default);
    RtActionResponse SimulateRtDryRun(SystemConfiguration config, RtSaleRequest? sale, RtAnnulmentRequest? annulment, RtZReportRequest? zReport, string? tenderCategory, DateTime utcNow);
}
