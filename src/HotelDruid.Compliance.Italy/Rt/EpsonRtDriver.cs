using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy.Rt;

/// <summary>
/// Epson RT driver (FP-81 II RT, FP-90III RT) using the published Epson ePOS Fiscal Print / fpmate.cgi
/// SOAP/XML over HTTP protocol at http://&lt;ip&gt;/cgi-bin/fpmate.cgi.
/// Supports browser-relay (CORS) mode via Epson ePOS Fiscal Print.
/// </summary>
public sealed class EpsonRtDriver : IRtDeviceDriver
{
    private static readonly XNamespace SoapNs = "http://schemas.xmlsoap.org/soap/envelope/";

    public ItalyRtBrandDescriptor Descriptor { get; } = new(
        BrandId: RtDriverRegistry.EpsonBrand,
        DisplayName: "Epson FP-81 II RT / FP-90III RT (fpmate.cgi SOAP/XML)",
        SupportedModels: ["FP-81 II RT", "FP-90III RT"],
        Transport: "http-soap-xml",
        BrowserRelaySupported: true,
        SpecVerified: true,
        SpecStatus: "verified",
        SupportsRefundsAndAnnulments: true,
        IsSimulated: false,
        SupportsBasicAuth: false,
        OfficialSpecUrl: "https://download.epson-biz.com/modules/pos/index.php?page=single_soft&cid=6456",
        Notes: "SOAP/XML over HTTP at /cgi-bin/fpmate.cgi. Browser/CORS relay supported via ePOS Fiscal Print.");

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

        var xml = WrapSoap(receipt);
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: "sale",
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/cgi-bin/fpmate.cgi"),
            ContentType: "text/xml; charset=utf-8",
            Headers: new Dictionary<string, string>(),
            Body: xml,
            BrowserRelaySupported: true,
            IsSimulated: false);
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
                    "Epson RT VOID/REFUND requires the RT device matricola.")
            ]));
        }

        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var isRefund = string.Equals(request.Kind, "refund", StringComparison.OrdinalIgnoreCase);
        var verb = isRefund ? "REFUND" : "VOID";
        // Epson FP-81 II RT / FP-90III RT: messageType="4" carries VOID/REFUND <zRepNumber> <docNumber> <dd-MM-yyyy> <matricola>
        var refMessage = $"{verb} {request.OriginalZReportNumber!.Trim()} {request.OriginalDocumentNumber!.Trim()} {request.OriginalReceiptDate!.Value:dd-MM-yyyy} {matricola}";

        var receipt = new XElement("printerFiscalReceipt",
            new XElement("beginFiscalReceipt", new XAttribute("operator", op)),
            new XElement("printRecMessage",
                new XAttribute("operator", op),
                new XAttribute("messageType", "4"),
                new XAttribute("message", refMessage)));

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

        var xml = WrapSoap(receipt);
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: isRefund ? "refund" : "annulment",
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/cgi-bin/fpmate.cgi"),
            ContentType: "text/xml; charset=utf-8",
            Headers: new Dictionary<string, string>(),
            Body: xml,
            BrowserRelaySupported: true,
            IsSimulated: false);
    }

    public RtDeviceCommand BuildZReportCommand(ItalyRtSettingsDto settings, RtZReportRequest request, string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var report = new XElement("printerFiscalReport",
            new XElement("printZReport",
                new XAttribute("operator", op),
                new XAttribute("timeout", "10000")));
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: "z-report",
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/cgi-bin/fpmate.cgi"),
            ContentType: "text/xml; charset=utf-8",
            Headers: new Dictionary<string, string>(),
            Body: WrapSoap(report),
            BrowserRelaySupported: true,
            IsSimulated: false);
    }

    public RtDeviceCommand BuildStatusCommand(ItalyRtSettingsDto settings, string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var cmd = new XElement("printerCommand",
            new XElement("queryPrinterStatus", new XAttribute("operator", op)));
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: "status",
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/cgi-bin/fpmate.cgi"),
            ContentType: "text/xml; charset=utf-8",
            Headers: new Dictionary<string, string>(),
            Body: WrapSoap(cmd),
            BrowserRelaySupported: true,
            IsSimulated: false);
    }

    public RtDeviceCommand BuildTestPrintCommand(ItalyRtSettingsDto settings, string? authPassword)
    {
        var op = RtDriverHelpers.OperatorOrDefault(settings);
        var cmd = new XElement("printerNonFiscal",
            new XElement("beginNonFiscal", new XAttribute("operator", op)),
            new XElement("printNormal",
                new XAttribute("operator", op),
                new XAttribute("font", "1"),
                new XAttribute("data", "HotelDruid RT Test Print")),
            new XElement("endNonFiscal", new XAttribute("operator", op)));
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: "test-print",
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/cgi-bin/fpmate.cgi"),
            ContentType: "text/xml; charset=utf-8",
            Headers: new Dictionary<string, string>(),
            Body: WrapSoap(cmd),
            BrowserRelaySupported: true,
            IsSimulated: false);
    }

    public RtReceiptRecord ParseSaleResponse(ItalyRtSettingsDto settings, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var docNum = ChildValue(addInfo, "fiscalReceiptNumber") ?? ChildValue(resp, "fiscalReceiptNumber");
        var zNum = ChildValue(addInfo, "zRepNumber") ?? ChildValue(resp, "zRepNumber");
        var date = RtDriverHelpers.ParseFlexibleDate(ChildValue(addInfo, "fiscalReceiptDate"))
            ?? request.ReceiptDate
            ?? DateOnly.FromDateTime(utcNow);

        return new RtReceiptRecord(
            ReceiptId: $"epson-rt-{Guid.NewGuid():N}",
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
            Note: "Fiscalised by Epson RT via fpmate.cgi.");
    }

    public RtReceiptRecord ParseAnnulmentResponse(ItalyRtSettingsDto settings, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var docNum = ChildValue(addInfo, "fiscalReceiptNumber") ?? ChildValue(resp, "fiscalReceiptNumber");
        var zNum = ChildValue(addInfo, "zRepNumber") ?? ChildValue(resp, "zRepNumber");
        var date = RtDriverHelpers.ParseFlexibleDate(ChildValue(addInfo, "fiscalReceiptDate"))
            ?? DateOnly.FromDateTime(utcNow);
        var kind = string.Equals(request.Kind, "refund", StringComparison.OrdinalIgnoreCase) ? "refund" : "annulment";

        return new RtReceiptRecord(
            ReceiptId: $"epson-rt-{Guid.NewGuid():N}",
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
            Note: $"Epson RT {kind} referencing documento {request.OriginalZReportNumber}-{request.OriginalDocumentNumber}.");
    }

    public RtZReportRecord ParseZReportResponse(ItalyRtSettingsDto settings, RtZReportRequest request, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var zNum = ChildValue(addInfo, "zRepNumber") ?? ChildValue(resp, "zRepNumber");
        var date = RtDriverHelpers.ParseFlexibleDate(ChildValue(addInfo, "fiscalReceiptDate") ?? ChildValue(addInfo, "date"))
            ?? request.ClosureDate
            ?? DateOnly.FromDateTime(utcNow);
        var gross = TryParseDecimal(ChildValue(addInfo, "dailyAmount"));

        return new RtZReportRecord(
            ZReportId: $"epson-z-{Guid.NewGuid():N}",
            Brand: Descriptor.BrandId,
            Model: settings.Model,
            DeviceMatricola: settings.DeviceMatricola,
            ZReportNumber: zNum,
            ClosureDate: date,
            DocumentCount: TryParseInt(ChildValue(addInfo, "fiscalReceiptCount")),
            CashTotal: null,
            ElectronicTotal: null,
            GrossTotal: gross,
            IsSimulated: false,
            ExecutedAtUtc: utcNow,
            RawSummary: resp.Attribute("status")?.Value,
            Note: "Epson RT daily Z-report completed; device transmits daily corrispettivi directly to Agenzia delle Entrate.");
    }

    public RtDeviceStatusResult ParseStatusResponse(ItalyRtSettingsDto settings, string rawResponse, DateTime utcNow)
    {
        var resp = ParseResponseElement(rawResponse);
        var addInfo = FindDescendant(resp, "addInfo");
        var printerStatus = ChildValue(addInfo, "printerStatus") ?? resp.Attribute("status")?.Value ?? "OK";
        var ejStatus = ChildValue(addInfo, "ejStatus");
        return new RtDeviceStatusResult(
            Brand: Descriptor.BrandId,
            Model: settings.Model,
            Online: true,
            PrinterStatus: printerStatus,
            FiscalMemoryStatus: ejStatus,
            DeviceMatricola: settings.DeviceMatricola,
            IsSimulated: false,
            CheckedAtUtc: utcNow,
            Note: "Epson RT responded OK.");
    }

    public Task<string> ExecuteDirectAsync(ItalyRtSettingsDto settings, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default)
        => RtDriverHelpers.SendHttpXmlAsync(command, httpClient, cancellationToken);

    private static string WrapSoap(XElement bodyContent)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(SoapNs + "Envelope",
                new XAttribute(XNamespace.Xmlns + "s", SoapNs.NamespaceName),
                new XElement(SoapNs + "Body", bodyContent)));
        return doc.Declaration + Environment.NewLine + doc.Root!.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement ParseResponseElement(string rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            throw new InvalidOperationException("Epson RT returned an empty response.");
        var doc = XDocument.Parse(rawResponse);
        var resp = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Epson RT XML response is missing the <response> element.");
        var success = resp.Attribute("success")?.Value;
        if (!string.Equals(success, "true", StringComparison.OrdinalIgnoreCase))
        {
            var code = resp.Attribute("code")?.Value ?? "UNKNOWN";
            var status = resp.Attribute("status")?.Value ?? "";
            throw new InvalidOperationException($"Epson RT rejected the command (code={code}, status={status}).");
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

    private static decimal? TryParseDecimal(string? s)
        => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static int? TryParseInt(string? s)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;
}
