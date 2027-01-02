using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy.Rt;

/// <summary>
/// RCH Print!F RT driver using HTTP XML at http://&lt;ip&gt;/service.cgi with
/// &lt;Service&gt;&lt;cmd&gt;...&lt;/cmd&gt;&lt;/Service&gt;.
/// Implemented: sale (=R&lt;dept&gt;/$&lt;cents&gt;/*&lt;qty&gt;/(&lt;desc&gt;), =T&lt;tender&gt;/$&lt;cents&gt;), Z-report (=C3/=C10), status (=s).
/// Unverified: browser CORS, annulment/refund format, and document-number response layout.
/// </summary>
public sealed class RchRtDriver : IRtDeviceDriver
{
    public ItalyRtBrandDescriptor Descriptor { get; } = new(
        BrandId: RtDriverRegistry.RchBrand,
        DisplayName: "RCH Print!F (/service.cgi XML — partial)",
        SupportedModels: ["Print!F", "Print!F RT"],
        Transport: "http-xml",
        BrowserRelaySupported: false,
        SpecVerified: false,
        SpecStatus: "partial-unverified",
        SupportsRefundsAndAnnulments: false,
        IsSimulated: false,
        SupportsBasicAuth: false,
        OfficialSpecUrl: "https://www.rch.it/en/products/fiscal-printers/print-f",
        Notes: "Sale, Z-report (=C3/=C10) and status implemented. Browser CORS, annulment/refund format, and document-number response layout are unverified.");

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
        var cmds = new List<XElement> { new("cmd", "=K") };
        foreach (var line in lines)
        {
            var unitCents = (long)Math.Round(line.UnitGrossPrice * 100m, 0, MidpointRounding.AwayFromZero);
            var qty = FormatQuantity(line.Quantity);
            var desc = SanitizeDescription(line.Description);
            cmds.Add(new XElement("cmd", $"=R{line.DepartmentNumber}/${unitCents}/*{qty}/({desc})"));
        }

        var totalCents = (long)Math.Round(lines.Sum(l => l.LineGrossTotal) * 100m, 0, MidpointRounding.AwayFromZero);
        cmds.Add(new XElement("cmd", $"=T{payment.DevicePaymentType}/${totalCents}"));

        return BuildServiceCommand(settings, "sale", cmds);
    }

    public RtDeviceCommand BuildAnnulmentCommand(
        ItalyRtSettingsDto settings,
        RtAnnulmentRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword)
        => throw new RtOperationNotSupportedException(
            Descriptor.BrandId,
            request.Kind ?? "annulment",
            "RCH Print!F refunds and annulments are not supported until spec verified.");

    public RtDeviceCommand BuildZReportCommand(ItalyRtSettingsDto settings, RtZReportRequest request, string? authPassword)
        => BuildServiceCommand(settings, "z-report", [new XElement("cmd", "=C3"), new XElement("cmd", "=C10")]);

    public RtDeviceCommand BuildStatusCommand(ItalyRtSettingsDto settings, string? authPassword)
        => BuildServiceCommand(settings, "status", [new XElement("cmd", "=s")]);

    public RtDeviceCommand BuildTestPrintCommand(ItalyRtSettingsDto settings, string? authPassword)
        => BuildServiceCommand(settings, "test-print",
        [
            new XElement("cmd", "=j"),
            new XElement("cmd", """="HotelDruid RT Test Print" """.Trim()),
            new XElement("cmd", "=J")
        ]);

    public RtReceiptRecord ParseSaleResponse(ItalyRtSettingsDto settings, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
    {
        var root = ParseServiceResponse(rawResponse);
        var docNum = FindValue(root, "docNum", "documentNumber", "fiscalReceiptNumber");
        var zNum = FindValue(root, "zNum", "zRepNumber", "nClose");
        var date = request.ReceiptDate ?? DateOnly.FromDateTime(utcNow);

        return new RtReceiptRecord(
            ReceiptId: $"rch-rt-{Guid.NewGuid():N}",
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
            Note: docNum is null
                ? "RCH Print!F accepted the sale; document-number response format is unverified and was not returned."
                : "RCH Print!F accepted the sale.");
    }

    public RtReceiptRecord ParseAnnulmentResponse(ItalyRtSettingsDto settings, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
        => throw new RtOperationNotSupportedException(
            Descriptor.BrandId,
            request.Kind ?? "annulment",
            "RCH Print!F refunds and annulments are not supported until spec verified.");

    public RtZReportRecord ParseZReportResponse(ItalyRtSettingsDto settings, RtZReportRequest request, string rawResponse, DateTime utcNow)
    {
        var root = ParseServiceResponse(rawResponse);
        var zNum = FindValue(root, "zNum", "zRepNumber", "nClose");
        var date = request.ClosureDate ?? DateOnly.FromDateTime(utcNow);
        return new RtZReportRecord(
            ZReportId: $"rch-z-{Guid.NewGuid():N}",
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
            RawSummary: FindValue(root, "res", "status") ?? "OK",
            Note: "RCH Print!F daily Z-report (=C3/=C10) sent.");
    }

    public RtDeviceStatusResult ParseStatusResponse(ItalyRtSettingsDto settings, string rawResponse, DateTime utcNow)
    {
        var root = ParseServiceResponse(rawResponse);
        var status = FindValue(root, "res", "status") ?? "OK";
        return new RtDeviceStatusResult(
            Brand: Descriptor.BrandId,
            Model: settings.Model,
            Online: true,
            PrinterStatus: status,
            FiscalMemoryStatus: null,
            DeviceMatricola: settings.DeviceMatricola,
            IsSimulated: false,
            CheckedAtUtc: utcNow,
            Note: "RCH Print!F status responded OK.");
    }

    public Task<string> ExecuteDirectAsync(ItalyRtSettingsDto settings, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default)
        => RtDriverHelpers.SendHttpXmlAsync(command, httpClient, cancellationToken);

    private RtDeviceCommand BuildServiceCommand(ItalyRtSettingsDto settings, string operation, IEnumerable<XElement> cmds)
    {
        var root = new XElement("Service", cmds);
        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var xml = doc.Declaration + Environment.NewLine + doc.Root!.ToString(SaveOptions.DisableFormatting);
        return new RtDeviceCommand(
            Brand: Descriptor.BrandId,
            Operation: operation,
            HttpMethod: "POST",
            TargetUrl: RtDriverHelpers.BuildHttpUrl(settings, "/service.cgi"),
            ContentType: "application/xml; charset=utf-8",
            Headers: new Dictionary<string, string>(),
            Body: xml,
            BrowserRelaySupported: false,
            IsSimulated: false);
    }

    private static XElement ParseServiceResponse(string rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            throw new InvalidOperationException("RCH Print!F returned an empty response.");
        var doc = XDocument.Parse(rawResponse);
        var root = doc.Root ?? throw new InvalidOperationException("RCH Print!F returned invalid XML.");
        var err = FindValue(root, "err", "error");
        if (!string.IsNullOrWhiteSpace(err) && !string.Equals(err, "0", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"RCH Print!F rejected the command (err={err}).");
        return root;
    }

    private static string? FindValue(XElement root, params string[] localNames)
    {
        foreach (var name in localNames)
        {
            var el = root.DescendantsAndSelf().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (el is not null && !string.IsNullOrWhiteSpace(el.Value))
                return el.Value.Trim();
        }
        return null;
    }

    private static string FormatQuantity(decimal qty)
        => qty == Math.Truncate(qty)
            ? ((int)qty).ToString(CultureInfo.InvariantCulture)
            : qty.ToString("0.###", CultureInfo.InvariantCulture);

    private static string SanitizeDescription(string desc)
    {
        var clean = desc.Replace("(", " ").Replace(")", " ").Replace("/", " ").Trim();
        return clean.Length <= 30 ? clean : clean[..30];
    }
}
