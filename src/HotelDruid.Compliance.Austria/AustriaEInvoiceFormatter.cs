using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

/// <summary>
/// Austrian Federal B2G e-invoicing (e-rechnung.gv.at / USP):
/// Supports ebInterface 6.1 XML export AND documents EN 16931 / PEPPOL BIS Billing 3.0 reuse
/// (e-rechnung.gv.at accepts both ebInterface and PEPPOL/EN 16931).
/// VAT rate is resolved from the dated runtime AT VAT table (at-vat); never hardcoded.
/// </summary>
public static class AustriaEInvoiceFormatter
{
    public const string Format = "at-ebinterface-6.1-xml";
    public const string OfficialSpecUrl = "https://www.erechnung.gv.at/erb?view=info_ueberblick";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Austria?.EInvoice;
        var cfgErr = AustriaComplianceRegistration.ValidateEInvoice(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.EInvoiceObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.EInvoice", cfgErr));
        }

        if (string.IsNullOrWhiteSpace(context.HotelName))
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.EInvoiceObligationId,
                "hotel", "system", "Hotel configuration", "Settings.HotelName",
                "HotelName is required for Austrian ebInterface Biller/Address/Name."));
        }

        if (context.VatRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.EInvoiceObligationId,
                "hotel", "system", "Runtime VAT rate table", "ComplianceSeedRates/AT.json#at-vat",
                "Missing dated runtime Austrian VAT rate table ('at-vat')."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.VatRateTable, context.PeriodTo, "accommodation") is null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.EInvoiceObligationId,
                "hotel", "system", "Runtime VAT rate table", "at-vat/accommodation",
                $"No effective Austrian VAT rate on {context.PeriodTo:yyyy-MM-dd} for category 'accommodation'."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Austria!.EInvoice!;
        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, "accommodation")!;
        var vatRate = resolvedVat.Amount;
        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        XNamespace eb = "http://www.ebinterface.at/schema/6p1/";
        var invoiceEls = new List<XElement>();
        foreach (var inv in periodInvoices)
        {
            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            var net = inv.NetTotal > 0m ? inv.NetTotal : Math.Round(gross / (1m + (vatRate / 100m)), 2, MidpointRounding.AwayFromZero);
            var vat = inv.TaxTotal > 0m ? inv.TaxTotal : gross - net;

            invoiceEls.Add(new XElement(eb + "Invoice",
                new XAttribute("GeneratingSystem", "HotelDruid"),
                new XAttribute("DocumentType", "Invoice"),
                new XAttribute("InvoiceCurrency", inv.Currency),
                new XElement(eb + "InvoiceNumber", inv.DocumentNumber),
                new XElement(eb + "InvoiceDate", inv.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XElement(eb + "Biller",
                    new XElement(eb + "VATIdentificationNumber", settings.UidNumber!.Trim().ToUpperInvariant()),
                    new XElement(eb + "Address",
                        new XElement(eb + "Name", context.HotelName!.Trim()),
                        new XElement(eb + "Country", new XAttribute("CountryCode", "AT")))),
                string.IsNullOrWhiteSpace(settings.DefaultOrderReference)
                    ? null
                    : new XElement(eb + "OrderReference", new XElement(eb + "OrderID", settings.DefaultOrderReference.Trim())),
                new XElement(eb + "Tax",
                    new XElement(eb + "TaxItem",
                        new XElement(eb + "TaxableAmount", net.ToString("F2", CultureInfo.InvariantCulture)),
                        new XElement(eb + "TaxPercent", new XAttribute("TaxCategoryCode", "S"), vatRate.ToString("F2", CultureInfo.InvariantCulture)),
                        new XElement(eb + "TaxAmount", vat.ToString("F2", CultureInfo.InvariantCulture)))),
                new XElement(eb + "TotalGrossAmount", gross.ToString("F2", CultureInfo.InvariantCulture)),
                new XElement(eb + "PayableAmount", gross.ToString("F2", CultureInfo.InvariantCulture))));
        }

        var xdoc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("EbInterfaceBatch",
                new XAttribute("profile", settings.Profile ?? "ebinterface-6.1"),
                new XAttribute("en16931ReusableVia", "/api/billing/documents/{id}/render?format=einvoice"),
                invoiceEls));

        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString();
        var docId = $"at-ebinterface-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: AustriaComplianceRegistration.CountryCode,
            ObligationId: AustriaComplianceRegistration.EInvoiceObligationId,
            Format: Format,
            FileName: $"ebinterface-at-{context.PeriodFrom:yyyy-MM-dd}.xml",
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: periodInvoices.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["profile"] = settings.Profile ?? "ebinterface-6.1",
                ["uidNumber"] = settings.UidNumber!.Trim().ToUpperInvariant(),
                ["vatRatePercent"] = vatRate,
                ["invoiceCount"] = periodInvoices.Count,
                ["en16931Endpoint"] = "/api/billing/documents/{id}/render?format=einvoice",
                ["transmissionMode"] = "dry-run"
            });
    }
}
