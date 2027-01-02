using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Switzerland;

/// <summary>
/// Swiss QR-bill generator following SIX Swiss Payment Standards Implementation Guidelines v2.3:
/// - SPC 0200 CRLF payload (32 lines)
/// - Mandatory structured address (Address Type "S") effective 21 November 2025
/// - QR-IBAN (IID 30000-31999) with QRR 27-digit Mod-10 recursive reference, or regular CH/LI IBAN with NON
/// - Resolves dated Swiss VAT rates (e.g. 8.1% standard / 3.8% accommodation since 2024-01-01) from runtime rate table "vat-ch"
/// Note: SIX eBill (B2C/B2B bank portal) is documented as an open/future integration note.
/// </summary>
public static class QrBillFormatter
{
    public const string Format = "ch-six-qrbill-spc";
    public const string OfficialSpecUrl = "https://www.six-group.com/dam/download/banking-services/standardization/qr-bill/ig-qr-bill-delta-guide-v2.3-en.pdf";

    private static readonly int[] Mod10Table = [0, 9, 4, 6, 8, 2, 7, 1, 3, 5];

    public static bool IsQrIban(string iban)
    {
        var clean = iban.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (clean.Length != 21 || !(clean.StartsWith("CH", StringComparison.Ordinal) || clean.StartsWith("LI", StringComparison.Ordinal)))
            return false;
        if (!int.TryParse(clean.AsSpan(4, 5), NumberStyles.None, CultureInfo.InvariantCulture, out var iid))
            return false;
        return iid >= 30000 && iid <= 31999;
    }

    public static string ComputeQrrReference(string seedDigits)
    {
        var digits = new string(seedDigits.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length > 26) digits = digits[^26..];
        var body = digits.PadLeft(26, '0');
        var carry = 0;
        foreach (var ch in body)
            carry = Mod10Table[(carry + (ch - '0')) % 10];
        var check = (10 - carry) % 10;
        return body + check.ToString(CultureInfo.InvariantCulture);
    }

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Switzerland?.QrBill;
        var err = SwitzerlandComplianceRegistration.ValidateQrBill(settings);
        if (err is not null)
        {
            missing.Add(new(SwitzerlandComplianceRegistration.QrBillObligationId, "hotel", "system",
                "Swiss QR-bill settings", "Compliance.Switzerland.QrBill", err));
        }
        return new(missing.Count == 0, missing);
    }

    public static string BuildSingleSpcPayload(
        SwitzerlandQrBillSettings settings,
        decimal amount,
        string? documentNumber,
        string? debtorName = null,
        string? debtorStreet = null,
        string? debtorBuilding = null,
        string? debtorPostal = null,
        string? debtorTown = null,
        string? debtorCountry = null,
        string? unstructuredMessage = null)
    {
        var iban = settings.QrIban!.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        var isQr = IsQrIban(iban);
        var refType = isQr ? "QRR" : "NON";
        var reference = isQr ? ComputeQrrReference(documentNumber ?? "0") : "";
        var hasDebtor = !string.IsNullOrWhiteSpace(debtorName)
                        && !string.IsNullOrWhiteSpace(debtorPostal)
                        && !string.IsNullOrWhiteSpace(debtorTown)
                        && !string.IsNullOrWhiteSpace(debtorCountry);

        var lines = new[]
        {
            "SPC",
            "0200",
            "1",
            iban,
            "S",
            Sanitize(settings.CreditorName, 70),
            Sanitize(settings.CreditorStreet, 70),
            Sanitize(settings.CreditorBuildingNumber, 16),
            Sanitize(settings.CreditorPostalCode, 16),
            Sanitize(settings.CreditorTown, 35),
            Sanitize(settings.CreditorCountry, 2).ToUpperInvariant(),
            "", "", "", "", "", "", "",
            amount > 0 ? amount.ToString("0.00", CultureInfo.InvariantCulture) : "",
            settings.Currency.Trim().ToUpperInvariant(),
            hasDebtor ? "S" : "",
            hasDebtor ? Sanitize(debtorName, 70) : "",
            hasDebtor ? Sanitize(debtorStreet, 70) : "",
            hasDebtor ? Sanitize(debtorBuilding, 16) : "",
            hasDebtor ? Sanitize(debtorPostal, 16) : "",
            hasDebtor ? Sanitize(debtorTown, 35) : "",
            hasDebtor ? Sanitize(debtorCountry, 2).ToUpperInvariant() : "",
            refType,
            reference,
            Sanitize(unstructuredMessage, 140),
            "EPD",
            ""
        };

        return string.Join("\r\n", lines);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid) throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Switzerland!.QrBill!;
        var vatTable = context.TaxRateTable;
        var resolvedVatAccommodation = ComplianceTaxRateResolver.Resolve(vatTable, context.PeriodFrom, "accommodation");
        var resolvedVatStandard = ComplianceTaxRateResolver.Resolve(vatTable, context.PeriodFrom, "standard");

        var invoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        var count = 0;

        if (invoices.Count > 0)
        {
            foreach (var inv in invoices)
            {
                if (count > 0) sb.Append("\r\n---\r\n");
                var vatRateOnDate = ComplianceTaxRateResolver.Resolve(vatTable, inv.IssueDate, "accommodation")?.Amount;
                var msg = vatRateOnDate is decimal r
                    ? $"Invoice {inv.DocumentNumber} (CH accommodation VAT {r.ToString("0.0", CultureInfo.InvariantCulture)}%)"
                    : $"Invoice {inv.DocumentNumber}";
                sb.Append(BuildSingleSpcPayload(settings, inv.CityTaxTotal, inv.DocumentNumber, unstructuredMessage: msg));
                count++;
            }
        }
        else
        {
            sb.Append(BuildSingleSpcPayload(settings, 0m, $"{context.PeriodFrom:yyyyMMdd}001",
                unstructuredMessage: $"HotelDruid QR-bill {context.PeriodFrom:yyyy-MM-dd}"));
            count = 1;
        }

        var fileName = $"swiss-qrbill-{context.PeriodFrom:yyyy-MM-dd}.txt";
        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SwitzerlandComplianceRegistration.CountryCode,
            SwitzerlandComplianceRegistration.QrBillObligationId,
            Format, fileName, "text/plain; charset=utf-8", sb.ToString(),
            context.UtcNow, context.PeriodFrom, context.PeriodTo, count, true, "generated",
            new Dictionary<string, object?>
            {
                ["qrIban"] = settings.QrIban!.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant(),
                ["isQrIban"] = IsQrIban(settings.QrIban!),
                ["addressType"] = "S",
                ["currency"] = settings.Currency.Trim().ToUpperInvariant(),
                ["invoices"] = invoices.Count,
                ["accommodationVatPercent"] = resolvedVatAccommodation?.Amount,
                ["standardVatPercent"] = resolvedVatStandard?.Amount,
                ["eBillNote"] = "SIX eBill (B2C/B2B bank portal) is deferred as an open future integration."
            });
    }

    private static string Sanitize(string? s, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var cleaned = s.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        return cleaned.Length <= maxLen ? cleaned : cleaned[..maxLen];
    }
}
