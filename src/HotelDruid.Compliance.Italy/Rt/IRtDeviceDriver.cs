using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy.Rt;

public sealed record RtResolvedLine(
    string Description,
    decimal Quantity,
    decimal UnitGrossPrice,
    decimal LineGrossTotal,
    string VatCategoryCode,
    decimal VatRatePercent,
    int DepartmentNumber);

public sealed record RtResolvedPayment(
    string PaymentMethod,
    string TenderCategory,
    string DevicePaymentType,
    string DevicePaymentIndex,
    string Label);

/// <summary>
/// Per-brand Registratore Telematico (RT) device driver contract.
/// Every concrete driver lives strictly inside HotelDruid.Compliance.Italy.
/// </summary>
public interface IRtDeviceDriver
{
    ItalyRtBrandDescriptor Descriptor { get; }

    ComplianceValidationResult ValidateConfiguration(ItalyRtSettingsDto settings, ComplianceTaxRateTable? vatRateTable);

    RtDeviceCommand BuildSaleCommand(
        ItalyRtSettingsDto settings,
        RtSaleRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword);

    RtDeviceCommand BuildAnnulmentCommand(
        ItalyRtSettingsDto settings,
        RtAnnulmentRequest request,
        IReadOnlyList<RtResolvedLine> lines,
        RtResolvedPayment payment,
        string? authPassword);

    RtDeviceCommand BuildZReportCommand(ItalyRtSettingsDto settings, RtZReportRequest request, string? authPassword);

    RtDeviceCommand BuildStatusCommand(ItalyRtSettingsDto settings, string? authPassword);

    RtDeviceCommand BuildTestPrintCommand(ItalyRtSettingsDto settings, string? authPassword);

    RtReceiptRecord ParseSaleResponse(
        ItalyRtSettingsDto settings,
        RtSaleRequest request,
        string tenderCategory,
        string rawResponse,
        DateTime utcNow);

    RtReceiptRecord ParseAnnulmentResponse(
        ItalyRtSettingsDto settings,
        RtAnnulmentRequest request,
        string tenderCategory,
        string rawResponse,
        DateTime utcNow);

    RtZReportRecord ParseZReportResponse(
        ItalyRtSettingsDto settings,
        RtZReportRequest request,
        string rawResponse,
        DateTime utcNow);

    RtDeviceStatusResult ParseStatusResponse(
        ItalyRtSettingsDto settings,
        string rawResponse,
        DateTime utcNow);

    Task<string> ExecuteDirectAsync(
        ItalyRtSettingsDto settings,
        RtDeviceCommand command,
        HttpClient httpClient,
        CancellationToken cancellationToken = default);
}

public static class RtDriverRegistry
{
    public const string SimulatorBrand = "simulator";
    public const string EpsonBrand = "epson";
    public const string CustomBrand = "custom";
    public const string RchBrand = "rch";
    public const string DitronBrand = "ditron";
    public const string OlivettiBrand = "olivetti";

    public static readonly IReadOnlyDictionary<string, IRtDeviceDriver> Drivers =
        new Dictionary<string, IRtDeviceDriver>(StringComparer.OrdinalIgnoreCase)
        {
            [SimulatorBrand] = new SimulatorRtDriver(),
            [EpsonBrand] = new EpsonRtDriver(),
            [CustomBrand] = new CustomRtDriver(),
            [RchBrand] = new RchRtDriver(),
            [DitronBrand] = new DitronRtDriver(),
            [OlivettiBrand] = new OlivettiRtDriver()
        };

    public static IReadOnlyList<ItalyRtBrandDescriptor> AllDescriptors =>
        Drivers.Values.Select(d => d.Descriptor).ToList();

    public static IRtDeviceDriver? TryResolve(string? brandId)
    {
        var key = string.IsNullOrWhiteSpace(brandId) ? SimulatorBrand : brandId.Trim();
        return Drivers.TryGetValue(key, out var driver) ? driver : null;
    }

    public static IRtDeviceDriver ResolveOrThrow(string? brandId)
    {
        var driver = TryResolve(brandId);
        if (driver is not null)
            return driver;

        throw new ComplianceValidationException(new ComplianceValidationResult(false,
        [
            new ComplianceMissingItem(
                "rt-device",
                "hotel",
                "system",
                "RT device brand",
                "Compliance.Italy.Rt.Brand",
                $"Unknown Italy RT brand '{brandId}'. Supported brands: {string.Join(", ", Drivers.Keys)}.")
        ]));
    }
}

public static class RtDriverHelpers
{
    public static string BuildHttpUrl(ItalyRtSettingsDto settings, string path)
    {
        var scheme = settings.UseHttps ? "https" : "http";
        var host = settings.Host!.Trim();
        var port = settings.Port!.Value;
        var defaultPort = settings.UseHttps ? 443 : 80;
        var authority = port == defaultPort ? host : $"{host}:{port}";
        return $"{scheme}://{authority}{path}";
    }

    public static Dictionary<string, string> BuildBasicAuthHeaders(ItalyRtSettingsDto settings, string? authPassword)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(settings.AuthUsername) && !string.IsNullOrEmpty(authPassword))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.AuthUsername.Trim()}:{authPassword}"));
            headers["Authorization"] = $"Basic {token}";
        }
        return headers;
    }

    public static string OperatorOrDefault(ItalyRtSettingsDto settings)
        => string.IsNullOrWhiteSpace(settings.OperatorCode) ? "1" : settings.OperatorCode.Trim();

    public static void ValidateCommonHttpSettings(
        ItalyRtSettingsDto settings,
        ItalyRtBrandDescriptor descriptor,
        ComplianceTaxRateTable? vatRateTable,
        List<ComplianceMissingItem> missing)
    {
        var transport = (settings.Transport ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(transport))
        {
            missing.Add(Missing("RT transport", "Compliance.Italy.Rt.Transport",
                "Specify Transport ('direct-http' or 'browser-relay')."));
        }
        else if (transport == "browser-relay" && !descriptor.BrowserRelaySupported)
        {
            missing.Add(Missing("RT transport", "Compliance.Italy.Rt.Transport",
                $"Brand '{descriptor.BrandId}' does not support browser-relay mode ({descriptor.Notes})."));
        }
        else if (transport is not ("direct-http" or "browser-relay"))
        {
            missing.Add(Missing("RT transport", "Compliance.Italy.Rt.Transport",
                $"Unsupported Transport '{settings.Transport}' for brand '{descriptor.BrandId}'. Use 'direct-http' or 'browser-relay'."));
        }

        if (string.IsNullOrWhiteSpace(settings.Host))
        {
            missing.Add(Missing("RT device host / IP", "Compliance.Italy.Rt.Host",
                "Enter the LAN IP address or hostname of the Registratore Telematico. Empty is not defaulted."));
        }

        if (settings.Port is null or < 1 or > 65535)
        {
            missing.Add(Missing("RT device port", "Compliance.Italy.Rt.Port",
                "Enter a valid TCP port (1–65535, typically 80 or 443) for the Registratore Telematico."));
        }

        if (string.IsNullOrWhiteSpace(settings.DeviceMatricola))
        {
            missing.Add(Missing("RT device matricola", "Compliance.Italy.Rt.DeviceMatricola",
                "Enter the certified RT device serial / matricola registered on Agenzia delle Entrate."));
        }

        ValidateMappings(settings, vatRateTable, missing);
    }

    public static void ValidateMappings(
        ItalyRtSettingsDto settings,
        ComplianceTaxRateTable? vatRateTable,
        List<ComplianceMissingItem> missing)
    {
        if (settings.DepartmentMappings is null || settings.DepartmentMappings.Count == 0)
        {
            missing.Add(Missing("RT department (Reparto) mappings", "Compliance.Italy.Rt.DepartmentMappings",
                "Configure at least one VAT-to-Reparto department mapping (rates resolved from IT.json#it-vat)."));
        }
        else
        {
            for (var i = 0; i < settings.DepartmentMappings.Count; i++)
            {
                var d = settings.DepartmentMappings[i];
                if (d.DepartmentNumber is < 1 or > 99)
                {
                    missing.Add(Missing($"Department mapping #{i + 1}", $"Compliance.Italy.Rt.DepartmentMappings[{i}].DepartmentNumber",
                        "RT Reparto number must be between 1 and 99."));
                }
                if (string.IsNullOrWhiteSpace(d.VatCategoryCode) && d.VatRatePercent is null)
                {
                    missing.Add(Missing($"Department mapping #{i + 1}", $"Compliance.Italy.Rt.DepartmentMappings[{i}].VatCategoryCode",
                        "Specify a VAT category code from IT.json#it-vat (e.g. 'accommodation') or an explicit VatRatePercent."));
                }
                else if (!string.IsNullOrWhiteSpace(d.VatCategoryCode) && d.VatRatePercent is null && vatRateTable is not null)
                {
                    var resolved = ComplianceTaxRateResolver.Resolve(vatRateTable, DateOnly.FromDateTime(DateTime.UtcNow), d.VatCategoryCode);
                    if (resolved is null)
                    {
                        missing.Add(Missing($"VAT category '{d.VatCategoryCode}'", $"Compliance.Italy.Rt.DepartmentMappings[{i}].VatCategoryCode",
                            $"VAT category '{d.VatCategoryCode}' was not found in the runtime IT VAT rate table (IT.json#it-vat)."));
                    }
                }
            }
        }

        if (settings.PaymentMappings is null || settings.PaymentMappings.Count == 0)
        {
            missing.Add(Missing("RT payment tender mappings", "Compliance.Italy.Rt.PaymentMappings",
                "Configure cash and electronic payment mappings so the RT splits cash vs electronic totals (L. 207/2024 RT-POS pairing)."));
        }
        else
        {
            for (var i = 0; i < settings.PaymentMappings.Count; i++)
            {
                var p = settings.PaymentMappings[i];
                if (string.IsNullOrWhiteSpace(p.PaymentMethod))
                {
                    missing.Add(Missing($"Payment mapping #{i + 1}", $"Compliance.Italy.Rt.PaymentMappings[{i}].PaymentMethod",
                        "Specify a HotelDruid payment method key (e.g. 'cash', 'card', 'pos')."));
                }
                var cat = (p.TenderCategory ?? "").Trim().ToLowerInvariant();
                if (cat is not ("cash" or "electronic"))
                {
                    missing.Add(Missing($"Payment mapping '{p.PaymentMethod}' tender category", $"Compliance.Italy.Rt.PaymentMappings[{i}].TenderCategory",
                        "TenderCategory must be 'cash' or 'electronic' to satisfy L. 207/2024 / Provv. 424470/2025 RT-POS pairing."));
                }
                if (string.IsNullOrWhiteSpace(p.DevicePaymentType))
                {
                    missing.Add(Missing($"Payment mapping '{p.PaymentMethod}' device type", $"Compliance.Italy.Rt.PaymentMappings[{i}].DevicePaymentType",
                        "Specify the device payment type code (e.g. Epson/Custom: '0' cash, '2' electronic; RCH: '1' cash, '4' electronic)."));
                }
            }
        }
    }

    public static IReadOnlyList<RtResolvedLine> ResolveLines(
        ItalyRtSettingsDto settings,
        ComplianceTaxRateTable? vatRateTable,
        IReadOnlyList<RtSaleLineItem>? requestedLines,
        decimal fallbackGrossAmount,
        string? fallbackVatCategoryCode,
        DateOnly receiptDate)
    {
        var missing = new List<ComplianceMissingItem>();
        var deptMappings = settings.DepartmentMappings ?? [];
        if (deptMappings.Count == 0)
        {
            missing.Add(Missing("RT department mappings", "Compliance.Italy.Rt.DepartmentMappings",
                "Configure at least one VAT-to-Reparto department mapping before issuing an RT receipt."));
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));
        }

        var sourceLines = requestedLines is { Count: > 0 }
            ? requestedLines
            : [new RtSaleLineItem("Soggiorno", 1m, fallbackGrossAmount, fallbackVatCategoryCode ?? deptMappings[0].VatCategoryCode, null)];

        var resolved = new List<RtResolvedLine>(sourceLines.Count);
        for (var i = 0; i < sourceLines.Count; i++)
        {
            var line = sourceLines[i];
            if (string.IsNullOrWhiteSpace(line.Description))
            {
                missing.Add(Missing($"Line #{i + 1} description", $"Lines[{i}].Description", "Receipt line description is required."));
                continue;
            }
            if (line.Quantity <= 0)
            {
                missing.Add(Missing($"Line #{i + 1} quantity", $"Lines[{i}].Quantity", "Receipt line quantity must be greater than zero."));
                continue;
            }
            if (line.UnitGrossPrice <= 0)
            {
                missing.Add(Missing($"Line #{i + 1} unit price", $"Lines[{i}].UnitGrossPrice", "Receipt line unit gross price must be greater than zero."));
                continue;
            }

            var cat = line.VatCategoryCode?.Trim();
            ItalyRtDepartmentMappingDto? mapping = null;
            if (!string.IsNullOrWhiteSpace(cat))
            {
                mapping = deptMappings.FirstOrDefault(m =>
                    string.Equals(m.VatCategoryCode?.Trim(), cat, StringComparison.OrdinalIgnoreCase));
            }
            if (mapping is null && line.VatRatePercent.HasValue)
            {
                mapping = deptMappings.FirstOrDefault(m =>
                    m.VatRatePercent.HasValue && Math.Abs(m.VatRatePercent.Value - line.VatRatePercent.Value) < 0.001m);
            }
            if (mapping is null && string.IsNullOrWhiteSpace(cat) && line.VatRatePercent is null && deptMappings.Count == 1)
            {
                mapping = deptMappings[0];
            }

            if (mapping is null)
            {
                missing.Add(Missing($"Department mapping for line #{i + 1}", $"Lines[{i}].VatCategoryCode",
                    $"No RT Reparto mapping found for VAT category '{cat ?? "(none)"}' / rate '{line.VatRatePercent}'."));
                continue;
            }

            var effectiveCategory = cat ?? mapping.VatCategoryCode ?? "accommodation";
            decimal vatRate;
            if (line.VatRatePercent.HasValue)
            {
                vatRate = line.VatRatePercent.Value;
            }
            else if (mapping.VatRatePercent.HasValue)
            {
                vatRate = mapping.VatRatePercent.Value;
            }
            else
            {
                var rateLookup = ComplianceTaxRateResolver.Resolve(vatRateTable, receiptDate, effectiveCategory);
                if (rateLookup is null)
                {
                    missing.Add(Missing($"VAT rate for '{effectiveCategory}'", $"Compliance.Italy.Rt.DepartmentMappings",
                        $"No active VAT rate found in IT.json#it-vat for category '{effectiveCategory}' on {receiptDate:yyyy-MM-dd}."));
                    continue;
                }
                vatRate = rateLookup.Amount;
            }

            var lineGross = Math.Round(line.Quantity * line.UnitGrossPrice, 2, MidpointRounding.AwayFromZero);
            resolved.Add(new RtResolvedLine(
                Description: line.Description.Trim(),
                Quantity: line.Quantity,
                UnitGrossPrice: Math.Round(line.UnitGrossPrice, 2, MidpointRounding.AwayFromZero),
                LineGrossTotal: lineGross,
                VatCategoryCode: effectiveCategory,
                VatRatePercent: vatRate,
                DepartmentNumber: mapping.DepartmentNumber));
        }

        if (missing.Count > 0)
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));

        return resolved;
    }

    public static RtResolvedPayment ResolvePayment(ItalyRtSettingsDto settings, string? paymentMethod)
    {
        var method = paymentMethod?.Trim();
        var missing = new List<ComplianceMissingItem>();
        if (string.IsNullOrWhiteSpace(method))
        {
            missing.Add(Missing("Payment method", "PaymentMethod",
                "PaymentMethod is required so the RT tags cash vs electronic totals (L. 207/2024 RT-POS pairing)."));
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));
        }

        var mapping = (settings.PaymentMappings ?? []).FirstOrDefault(m =>
            string.Equals(m.PaymentMethod?.Trim(), method, StringComparison.OrdinalIgnoreCase));

        if (mapping is null)
        {
            missing.Add(Missing($"Payment mapping for '{method}'", "Compliance.Italy.Rt.PaymentMappings",
                $"Payment method '{method}' is not mapped in Compliance.Italy.Rt.PaymentMappings."));
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));
        }

        var category = (mapping.TenderCategory ?? "").Trim().ToLowerInvariant();
        if (category is not ("cash" or "electronic"))
        {
            missing.Add(Missing($"TenderCategory for '{method}'", "Compliance.Italy.Rt.PaymentMappings",
                $"TenderCategory for '{method}' must be 'cash' or 'electronic'."));
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));
        }

        if (string.IsNullOrWhiteSpace(mapping.DevicePaymentType))
        {
            missing.Add(Missing($"DevicePaymentType for '{method}'", "Compliance.Italy.Rt.PaymentMappings",
                $"DevicePaymentType for '{method}' is missing."));
            throw new ComplianceValidationException(new ComplianceValidationResult(false, missing));
        }

        var label = string.IsNullOrWhiteSpace(mapping.Label)
            ? (category == "cash" ? "CONTANTI" : "PAGAMENTO ELETTRONICO")
            : mapping.Label.Trim();

        return new RtResolvedPayment(
            PaymentMethod: method,
            TenderCategory: category,
            DevicePaymentType: mapping.DevicePaymentType.Trim(),
            DevicePaymentIndex: string.IsNullOrWhiteSpace(mapping.DevicePaymentIndex) ? "0" : mapping.DevicePaymentIndex.Trim(),
            Label: label);
    }

    public static async Task<string> SendHttpXmlAsync(
        RtDeviceCommand command,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(new HttpMethod(command.HttpMethod), command.TargetUrl);
        foreach (var kv in command.Headers)
        {
            req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
        req.Content = new StringContent(command.Body, Encoding.UTF8, command.ContentType.Split(';')[0].Trim());
        using var resp = await httpClient.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"RT device returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
        return body;
    }

    public static DateOnly? ParseFlexibleDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var s = raw.Trim();
        string[] formats = ["dd/MM/yyyy", "dd-MM-yyyy", "ddMMyyyy", "yyyy-MM-dd", "yyyyMMdd"];
        foreach (var fmt in formats)
        {
            if (DateOnly.TryParseExact(s, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d;
        }
        return null;
    }

    public static ComplianceMissingItem Missing(string label, string fieldPath, string reason) =>
        new("rt-device", "hotel", "system", label, fieldPath, reason);
}
