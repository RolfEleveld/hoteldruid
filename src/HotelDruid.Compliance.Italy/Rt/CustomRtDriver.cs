using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy.Rt;

/// <summary>
/// Custom RT driver (K3 F RT, KUBE X F RT, Q3X F RT) using plain XML over HTTP at
/// http://&lt;ip&gt;/xml/printer.htm with optional HTTP Basic Authentication.
/// Browser-relay capable.
/// </summary>
public sealed class CustomRtDriver : IRtDeviceDriver
{
    public ItalyRtBrandDescriptor Descriptor { get; } = new(
        BrandId: RtDriverRegistry.CustomBrand,
        DisplayName: "Custom K3 F RT / KUBE X F RT / Q3X F RT (/xml/printer.htm)",
        SupportedModels: ["K3 F RT", "KUBE X F RT", "Q3X F RT"],
        Transport: "http-xml",
        BrowserRelaySupported: true,
        SpecVerified: true,
        SpecStatus: "verified",
        SupportsRefundsAndAnnulments: true,
        IsSimulated: false,
        SupportsBasicAuth: true,
        OfficialSpecUrl: "https://www.custom.biz/en_GB/product/hardware/fiscal-printers",
        Notes: "Plain XML over HTTP at /xml/printer.htm with optional HTTP Basic Auth. Browser-relay supported.");

    public ComplianceValidationResult ValidateConfiguration(ItalyRtSettingsDto settings, ComplianceTaxRateTable? vatRateTable)
    {
        var missing = new List<ComplianceMissingItem>();
        RtDriverHelpers.ValidateCommonHttpSettings(settings, Descriptor, vatRateTable, missing);
        return missing.Count == 0 ? ComplianceValidationResult.Valid() : new ComplianceValidationResult(false, missing);
    }

    public RtDeviceCommand BuildSaleCommand(
        ItalyRtSettingsDto settings,
        RtSaleRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var receipt = new XElement("printerFiscalReceipt",
            new XElement("beginFiscalReceipt", new XAttribute("operator", op)));

        foreach (var line in lines)
        {
            receipt.Add(new XElement("printRecItem",
                new XAttribute("operator", op),
                new XAttribute("description", Truncate(line.Description, 40)),
                new XAttribute("quantity", FormatDecimal(line.Quantity)),
                new XAttribute("unitPrice", line.UnitGrossPrice.ToString("F2", CultureInfo.InvariantCulture)),
                new XAttribute("department", line.DepartmentNumber.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("justification", "1")));
        }

        var grossTotal = lines.Sum(l => l.LineGrossTotal);
        receipt.Add(new XElement("printRecTotal",
            new XAttribute("operator", op),
            new XAttribute("description", Truncate(payment.Label, 30)),
            new XAttribute("payment", grossTotal.ToString("F2", CultureInfo.InvariantCulture)),
            new XAttribute("paymentType", payment.DevicePaymentType),
            new XAttribute("index", payment.DevicePaymentIndex),
            new XAttribute("justification", "1")));

        receipt.Add(new XElement("endFiscalReceipt", new XAttribute("operator", op)));

        return BuildCommand(settings, "sale", receipt, authPassword);
    }

    public RtDeviceCommand BuildAnnulmentCommand(
        ItalyRtSettingsDto settings,
        RtAnnulmentRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword)
    {
        SimulatorRtDriver.ValidateOriginalReference(request);
        var matricola = !string.IsNullOrWhiteSpace(request.OriginalDeviceMatricola)
            ? request.OriginalDeviceMatricola.Trim()
            : settings.DeviceMatricola?.Trim();
        if (string.IsNullOrWhiteSpace(matricola))
        {
            throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                RtDriverHelpers.Missing("RT device matricola", "Compliance.Italy.Rt.DeviceMatricola",
                    "Custom RT beginRtDocAnnulment requires the RT device fiscalId / matricola.")
            ]));
        }

        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var isRefund = string.Equals(request.Kind, "refund", StringComparison.OrdinalIgnoreCase);
        // Custom RT: beginRtDocAnnulment type="1" (annulment/annullo) or type="2" (refund/reso)
        var receipt = new XElement("printerFiscalReceipt",
            new XElement("beginRtDocAnnulment",
                new XAttribute("operator", op),
                new XAttribute("type", isRefund ? "2" : "1"),
                new XAttribute("zRepNum", request.OriginalZReportNumber!.Trim()),
                new XAttribute("docNum", request.OriginalDocumentNumber!.Trim()),
                new XAttribute("date", request.OriginalReceiptDate!.Value.ToString("ddMMyyyy", CultureInfo.InvariantCulture)),
                new XAttribute("fiscalId", matricola)));

        foreach (var line in lines)
        {
            receipt.Add(new XElement("printRecItem",
                new XAttribute("operator", op),
                new XAttribute("description", Truncate(line.Description, 40)),
                new XAttribute("quantity", FormatDecimal(line.Quantity)),
                new XAttribute("unitPrice", line.UnitGrossPrice.ToString("F2", CultureInfo.InvariantCulture)),
                new XAttribute("department", line.DepartmentNumber.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("justification", "1")));
        }

        var grossTotal = lines.Sum(l => l.LineGrossTotal);
        receipt.Add(new XElement("printRecTotal",
            new XAttribute("operator", op),
            new XAttribute("description", Truncate(payment.Label, 30)),
            new XAttribute("payment", grossTotal.ToString("F2", CultureInfo.InvariantCulture)),
            new XAttribute("paymentType", payment.DevicePaymentType),
            new XAttribute("index", payment.DevicePaymentIndex),
            new XAttribute("justification", "1")));

        receipt.Add(new XElement("endFiscalReceipt", new XAttribute("operator", op)));

        return BuildCommand(settings, isRefund ? "refund" : "annulment", receipt, authPassword);
    }

    public RtDeviceCommand BuildZReportCommand(ItalyRtSettingsDto settings, RtZReportRequest request, string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var report = new XElement("printerFiscalReport",
            new XElement("printZReport", new XAttribute("operator", op)));
        return BuildCommand(settings, "z-report", report, authPassword);
    }

    public RtDeviceCommand BuildStatusCommand(ItalyRtSettingsDto settings, string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var cmd = new XElement("printerCommand",
            new XElement("queryPrinterStatus", new XAttribute("operator", op)));
        return BuildCommand(settings, "status", cmd, authPassword);
    }

    public RtDeviceCommand BuildTestPrintCommand(ItalyRtSettingsDto settings, string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var cmd = new XElement("printerNonFiscal",
            new XElement("beginNonFiscal", new XAttribute("operator", op)),
            new XElement("printNormal",
                new XAttribute("operator", op),
                new XAttribute("data", "HotelDruid RT Test Print")),
            new XElement("endNonFiscal", new XAttribute("operator", op)));
        return BuildCommand(settings, "test-print", cmd, authPassword);
    }

    public RtReceiptRecord ParseSaleResponse(ItalyRtSettingsDto settings, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var docNum = ChildValue(addInfo, "fiscalDoc") ?? ChildValue(resp, "fiscalDoc");
        var zNum = ChildValue(addInfo, "nClose") ?? ChildValue(resp, "nClose");
        var date = RtDriverHelpers.ParseFlexibleDate(ChildValue(addInfo, "date"))
            ?? request.ReceiptDate
            ?? DateOnly.FromDateTime(utcNow);

        return new RtReceiptRecord(
            ReceiptId: $"custom-rt-{Guid.NewGuid():N}",
            PaymentJournalId: request.PaymentJournalId,
            BookingId: request.BookingId,
            FolioId: request.FolioId,
            Kind: "sale",
            Brand: Descriptor.BrandId,
            Model: settings.Model,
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
            IsSimulated: false,
            Skipped: false,
            SkipReason: null,
            Status: "issued",
            RecordedAtUtc: utcNow,
            Note: "Fiscalised by Custom RT via /xml/printer.htm.");
    }

    public RtReceiptRecord ParseAnnulmentResponse(ItalyRtSettingsDto settings, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var docNum = ChildValue(addInfo, "fiscalDoc") ?? ChildValue(resp, "fiscalDoc");
        var zNum = ChildValue(addInfo, "nClose") ?? ChildValue(resp, "nClose");
        var date = RtDriverHelpers.ParseFlexibleDate(ChildValue(addInfo, "date"))
            ?? DateOnly.FromDateTime(utcNow);
        var kind = string.Equals(request.Kind, "refund", StringComparison.OrdinalIgnoreCase) ? "refund" : "annulment";

        return new RtReceiptRecord(
            ReceiptId: $"custom-rt-{Guid.NewGuid():N}",
            PaymentJournalId: request.RefundPaymentJournalId,
            BookingId: request.BookingId,
            FolioId: null,
            Kind: kind,
            Brand: Descriptor.BrandId,
            Model: settings.Model,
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
            IsSimulated: false,
            Skipped: false,
            SkipReason: null,
            Status: "issued",
            RecordedAtUtc: utcNow,
            Note: $"Custom RT {kind} referencing documento {request.OriginalZReportNumber}-{request.OriginalDocumentNumber}.");
    }

    public RtZReportRecord ParseZReportResponse(ItalyRtSettingsDto settings, RtZReportRequest request, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var zNum = ChildValue(addInfo, "nClose") ?? ChildValue(resp, "nClose");
        var date = RtDriverHelpers.ParseFlexibleDate(ChildValue(addInfo, "date"))
            ?? request.ClosureDate
            ?? DateOnly.FromDateTime(utcNow);

        return new RtZReportRecord(
            ZReportId: $"custom-z-{Guid.NewGuid():N}",
            Brand: Descriptor.BrandId,
            Model: settings.Model,
            DeviceMatricola: settings.DeviceMatricola,
            ZReportNumber: zNum,
            ClosureDate: date,
            DocumentCount: null,
            CashTotal: null,
            ElectronicTotal: null,
            GrossTotal: null,
            IsSimulated: false,
            ExecutedAtUtc: utcNow,
            RawSummary: resp.Attribute("status")?.Value,
            Note: "Custom RT daily Z-report completed; device transmits daily corrispettivi directly to Agenzia delle Entrate.");
    }

    public RtDeviceStatusResult ParseStatusResponse(ItalyRtSettingsDto settings, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var printerStatus = ChildValue(addInfo, "printerStatus") ?? resp.Attribute("status")?.Value ?? "OK";
        var memStatus = ChildValue(addInfo, "fiscalMemoryStatus");
        return new RtDeviceStatusResult(
            Brand: Descriptor.BrandId,
            Model: settings.Model,
            Online: true,
            PrinterStatus: printerStatus,
            FiscalMemoryStatus: memStatus,
            DeviceMatricola: settings.DeviceMatricola,
            IsSimulated: false,
            CheckedAtUtc: utcNow,
            Note: "Custom RT responded OK.");
    }

    public Task<string> ExecuteDirectAsync(ItalyRtSettingsDto settings, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default)
        => RtDriverHelpers.SendHttpXmlAsync(command, httpClient, cancellationToken);

    private RtDeviceCommand BuildCommand(ItalyRtSettingsDto settings, string operation, XElement root, string? authPassword)
    {
        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var xml = doc.Declaration + Environment.NewLine + doc.Root!.ToString(SaveOptions.DisableFormatting);
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: operation,
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/xml/printer.htm"),
            ContentType: "application/xml; charset=utf-8",
            Headers: RtDriverHelpers.BuildBasicAuthHeaders(settings, authPassword),
            Body: xml,
            BrowserRelaySupported: true,
            IsSimulated: false);
    }

    private static XElement ParseResponseElement(string rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            throw new InvalidOperationException("Custom RT returned an empty response.");
        var doc = XDocument.Parse(rawResponse);
        var resp = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Custom RT XML response is missing the <response> element.");
        var success = resp.Attribute("success")?.Value;
        if (!string.Equals(success, "true", StringComparison.OrdinalIgnoreCase))
        {
            var code = resp.Attribute("code")?.Value ?? "UNKNOWN";
            var status = resp.Attribute("status")?.Value ?? "";
            throw new InvalidOperationException($"Custom RT rejected the command (code={code}, status={status}).");
        }
        return resp;
    }

    private static XElement? FindDescendant(XElement parent, string localName)
        => parent.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private static string? ChildValue(XElement? parent, string localName)
        => parent?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value?.Trim();

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private static string FormatDecimal(decimal value)
        => value == Math.Truncate(value)
            ? ((int)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);
}
