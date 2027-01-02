using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// A structured invoice in the EN 16931 Cross-Industry Invoice syntax.
/// Germany accepts this family (XRechnung and ZUGFeRD). France uses the same syntax as Factur-X.
/// Italy's FatturaPA and Austria's ebInterface are different files. This does not replace them.
/// City tax is exported as VAT category E. Category O cannot share an invoice with standard-rated lines.
/// </summary>
public sealed record En16931Options(
    bool XRechnungProfile = false,
    string? BuyerReference = null,
    string? SellerContactName = null,
    string? SellerContactPhone = null,
    string? SellerContactEmail = null,
    string? SellerElectronicAddress = null,
    string? BuyerElectronicAddress = null,
    string? SellerTaxNumber = null,
    string? PaymentMeansCode = null,
    string? SellerIban = null,
    string? PaymentTermsDescription = null,
    DateOnly? DueDate = null);

public static class En16931Invoice
{
    public const string En16931GuidelineId = "urn:cen.eu:en16931:2017";
    public const string XRechnung30GuidelineId = "urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0";
    public const string PeppolBillingProcessId = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0";

    public static string Write(BillingIssuedSnapshotStorage snapshot, En16931Options? options = null)
    {
        var currency = string.IsNullOrWhiteSpace(snapshot.Currency) ? "EUR" : snapshot.Currency;
        var lines = snapshot.Lines.Count > 0
            ? snapshot.Lines
            : [new BillingLineStorage { Description = "Stay", Net = snapshot.NetTotal, Tax = snapshot.TaxTotal, Gross = snapshot.GrossTotal, TaxCategory = BillingTaxCategory.Standard }];
        var breakdown = snapshot.TaxBreakdown.Count > 0
            ? snapshot.TaxBreakdown
            : BillingTax.Breakdown(lines, currency, snapshot.BaseCurrency ?? currency, snapshot.ExchangeRate);

        var lineTotal = BillingMoney.Round(lines.Sum(line => line.Net), currency);
        var taxBasis = BillingMoney.Round(breakdown.Sum(row => row.Net), currency);
        var taxTotal = BillingMoney.Round(breakdown.Where(row => !IsCityTax(row)).Sum(row => row.Tax), currency);
        var grand = BillingMoney.Round(taxBasis + taxTotal, currency);
        var prepaid = BillingMoney.Round(snapshot.PrepaidAmount, currency);
        var due = BillingMoney.Round(grand - prepaid, currency);
        var departure = snapshot.DepartureDate ?? DateOnly.FromDateTime(snapshot.IssuedUtc);
        var arrival = snapshot.ArrivalDate ?? departure;

        return WriteDocument(
            snapshot.Number ?? "",
            snapshot.IssuedUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            arrival,
            departure,
            currency,
            snapshot.Seller,
            snapshot.Payer,
            snapshot.InvoiceRecipient,
            lines.Select(line => new ExportLine(
                line.Description ?? "Stay",
                line.Quantity <= 0 ? 1 : line.Quantity,
                line.Net,
                ExportCategory(line),
                line.TaxRate,
                Exemption(line))).ToList(),
            breakdown.Select(row => new ExportTax(
                ExportCategory(row),
                row.TaxRate,
                row.Net,
                IsCityTax(row) ? 0 : row.Tax,
                Exemption(row))).ToList(),
            lineTotal,
            taxBasis,
            taxTotal,
            grand,
            prepaid,
            due,
            string.Equals(snapshot.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase) ? "381"
                : string.Equals(snapshot.Type, BillingDocumentType.PrepaymentInvoice, StringComparison.OrdinalIgnoreCase) ? "386"
                : "380",
            snapshot.RelatedNumber,
            options);
    }

    public static string Write(DocumentContext ctx)
    {
        var currency = string.IsNullOrWhiteSpace(ctx.InvoiceCurrency) ? "EUR" : ctx.InvoiceCurrency;
        var taxes = ctx.Taxes.Select(tax =>
        {
            var city = string.Equals(tax.Label, "City tax", StringComparison.OrdinalIgnoreCase);
            var rate = Parse(tax.Rate);
            return new ExportTax(
                city ? BillingTaxCategory.Exempt : rate > 0 ? BillingTaxCategory.Standard : BillingTaxCategory.Zero,
                city ? 0 : rate,
                Parse(tax.Net),
                city ? 0 : Parse(tax.Tax),
                city ? BillingTax.CityTaxExemptionReason : null);
        }).ToList();

        var lines = ctx.Costs.Count > 0
            ? ctx.Costs.Select((cost, index) =>
            {
                var tax = index < taxes.Count ? taxes[index] : taxes.FirstOrDefault();
                var amount = Parse(cost.Amount);
                return new ExportLine(cost.Description, 1, amount, tax?.Category ?? BillingTaxCategory.Standard, tax?.Rate ?? 0, tax?.ExemptionReason);
            }).ToList()
            : [new ExportLine("Stay", 1, Parse(ctx.InvoiceTotalAmount), BillingTaxCategory.Standard, 0, null)];

        if (taxes.Count == 0)
            taxes.Add(new ExportTax(BillingTaxCategory.Zero, 0, lines.Sum(line => line.Net), 0, null));

        var lineTotal = lines.Sum(line => line.Net);
        var taxBasis = taxes.Sum(tax => tax.Basis);
        var taxTotal = taxes.Sum(tax => tax.Tax);
        var grand = taxBasis + taxTotal;
        var due = string.IsNullOrWhiteSpace(ctx.InvoiceTotalDue) ? grand : Parse(ctx.InvoiceTotalDue);
        var prepaid = Math.Max(0, grand - due);
        var departure = ParseDate(ctx.BookingDepartureDate) ?? ParseDate(ctx.DocumentToday) ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var arrival = ParseDate(ctx.BookingArrivalDate) ?? departure;

        return WriteDocument(
            ctx.InvoiceNumber,
            ctx.DocumentToday,
            arrival,
            departure,
            currency,
            new BillingPartySnapshotStorage
            {
                Name = ctx.HotelName,
                Street = ctx.HotelAddress,
                City = ctx.HotelCity,
                VatNumber = ctx.HotelVatNumber,
                Country = null
            },
            new BillingPartySnapshotStorage
            {
                Name = ctx.ClientFullName,
                Street = ctx.ClientStreet,
                StreetNumber = ctx.ClientStreetNumber,
                PostalCode = ctx.ClientPostalCode,
                City = ctx.ClientCity,
                Country = ctx.ClientNation,
                VatNumber = ctx.ClientVatNumber
            },
            null,
            lines,
            taxes,
            lineTotal,
            taxBasis,
            taxTotal,
            grand,
            prepaid,
            due,
            "380",
            null,
            null);
    }

    private static string WriteDocument(
        string number,
        string issueDate,
        DateOnly arrival,
        DateOnly departure,
        string currency,
        BillingPartySnapshotStorage? seller,
        BillingPartySnapshotStorage? buyer,
        BillingPartySnapshotStorage? recipient,
        List<ExportLine> lines,
        List<ExportTax> taxes,
        decimal lineTotal,
        decimal taxBasis,
        decimal taxTotal,
        decimal grand,
        decimal prepaid,
        decimal due,
        string typeCode,
        string? relatedNumber,
        En16931Options? options)
    {
        XNamespace rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
        XNamespace ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
        XNamespace udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";

        var isXRechnung = options?.XRechnungProfile == true;
        var settlement = new XElement(ram + "ApplicableHeaderTradeSettlement",
            new XElement(ram + "InvoiceCurrencyCode", currency));

        if (!string.IsNullOrWhiteSpace(options?.PaymentMeansCode) || !string.IsNullOrWhiteSpace(options?.SellerIban) || isXRechnung)
        {
            var code = !string.IsNullOrWhiteSpace(options?.PaymentMeansCode)
                ? options.PaymentMeansCode!.Trim()
                : !string.IsNullOrWhiteSpace(options?.SellerIban) ? "58" : "30";
            var pm = new XElement(ram + "SpecifiedTradeSettlementPaymentMeans",
                new XElement(ram + "TypeCode", code));
            if (!string.IsNullOrWhiteSpace(options?.SellerIban))
            {
                pm.Add(new XElement(ram + "PayeePartyCreditorFinancialAccount",
                    new XElement(ram + "IBANID", options.SellerIban!.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant())));
            }
            settlement.Add(pm);
        }

        foreach (var tax in taxes)
            settlement.Add(TradeTax(ram, tax));

        settlement.Add(new XElement(ram + "BillingSpecifiedPeriod",
            new XElement(ram + "StartDateTime",
                new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(arrival))),
            new XElement(ram + "EndDateTime",
                new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(departure)))));

        if (!string.IsNullOrWhiteSpace(options?.PaymentTermsDescription) || options?.DueDate is not null || isXRechnung)
        {
            var terms = new XElement(ram + "SpecifiedTradePaymentTerms");
            if (!string.IsNullOrWhiteSpace(options?.PaymentTermsDescription))
                terms.Add(new XElement(ram + "Description", options.PaymentTermsDescription!.Trim()));
            else if (options?.DueDate is null)
                terms.Add(new XElement(ram + "Description", "Payable upon receipt."));
            if (options?.DueDate is DateOnly dueDate)
            {
                terms.Add(new XElement(ram + "DueDateDateTime",
                    new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(dueDate))));
            }
            settlement.Add(terms);
        }

        var summation = new XElement(ram + "SpecifiedTradeSettlementHeaderMonetarySummation",
            new XElement(ram + "LineTotalAmount", Money(lineTotal)),
            new XElement(ram + "TaxBasisTotalAmount", Money(taxBasis)),
            new XElement(ram + "TaxTotalAmount", new XAttribute("currencyID", currency), Money(taxTotal)),
            new XElement(ram + "GrandTotalAmount", Money(grand)));
        if (prepaid != 0)
            summation.Add(new XElement(ram + "TotalPrepaidAmount", Money(prepaid)));
        summation.Add(new XElement(ram + "DuePayableAmount", Money(due)));
        settlement.Add(summation);
        if (!string.IsNullOrWhiteSpace(relatedNumber))
        {
            settlement.Add(new XElement(ram + "InvoiceReferencedDocument",
                new XElement(ram + "IssuerAssignedID", relatedNumber)));
        }

        var contextEl = new XElement(rsm + "ExchangedDocumentContext");
        if (isXRechnung)
        {
            contextEl.Add(new XElement(ram + "BusinessProcessSpecifiedDocumentContextParameter",
                new XElement(ram + "ID", PeppolBillingProcessId)));
        }
        contextEl.Add(new XElement(ram + "GuidelineSpecifiedDocumentContextParameter",
            new XElement(ram + "ID", isXRechnung ? XRechnung30GuidelineId : En16931GuidelineId)));

        var agreement = new XElement(ram + "ApplicableHeaderTradeAgreement");
        if (!string.IsNullOrWhiteSpace(options?.BuyerReference))
            agreement.Add(new XElement(ram + "BuyerReference", options.BuyerReference!.Trim()));
        agreement.Add(Party(ram, "SellerTradeParty", seller,
            contactName: options?.SellerContactName,
            contactPhone: options?.SellerContactPhone,
            contactEmail: options?.SellerContactEmail,
            electronicAddress: options?.SellerElectronicAddress ?? options?.SellerContactEmail ?? seller?.Email,
            taxNumberFallback: options?.SellerTaxNumber ?? seller?.TaxId,
            includeElectronicAddress: isXRechnung || !string.IsNullOrWhiteSpace(options?.SellerElectronicAddress)));
        agreement.Add(Party(ram, "BuyerTradeParty", buyer,
            electronicAddress: options?.BuyerElectronicAddress ?? buyer?.Email,
            includeElectronicAddress: isXRechnung || !string.IsNullOrWhiteSpace(options?.BuyerElectronicAddress)));

        var document = new XElement(rsm + "CrossIndustryInvoice",
            new XAttribute(XNamespace.Xmlns + "rsm", rsm),
            new XAttribute(XNamespace.Xmlns + "ram", ram),
            new XAttribute(XNamespace.Xmlns + "udt", udt),
            contextEl,
            new XElement(rsm + "ExchangedDocument",
                new XElement(ram + "ID", number),
                new XElement(ram + "TypeCode", string.IsNullOrWhiteSpace(typeCode) ? "380" : typeCode),
                new XElement(ram + "IssueDateTime",
                    new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(issueDate)))),
            new XElement(rsm + "SupplyChainTradeTransaction",
                lines.Select((line, index) => Line(ram, index + 1, line, currency)),
                agreement,
                Delivery(ram, udt, recipient, departure),
                settlement));

        return new XDocument(new XDeclaration("1.0", "utf-8", null), document).ToString();
    }

    private static XElement Delivery(XNamespace ram, XNamespace udt, BillingPartySnapshotStorage? recipient, DateOnly departure)
    {
        var delivery = new XElement(ram + "ApplicableHeaderTradeDelivery");
        if (recipient is not null && !string.IsNullOrWhiteSpace(recipient.Name))
            delivery.Add(Party(ram, "ShipToTradeParty", recipient));
        delivery.Add(new XElement(ram + "ActualDeliverySupplyChainEvent",
            new XElement(ram + "OccurrenceDateTime",
                new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(departure)))));
        return delivery;
    }

    private static XElement Line(XNamespace ram, int number, ExportLine line, string currency)
    {
        var quantity = line.Quantity <= 0 ? 1 : line.Quantity;
        var unit = BillingMoney.Round(line.Net / quantity, currency);
        var tax = new XElement(ram + "ApplicableTradeTax",
            new XElement(ram + "TypeCode", "VAT"));
        if (!string.IsNullOrWhiteSpace(line.ExemptionReason) && NeedsReason(line.Category))
            tax.Add(new XElement(ram + "ExemptionReason", line.ExemptionReason));
        tax.Add(new XElement(ram + "CategoryCode", line.Category));
        tax.Add(new XElement(ram + "RateApplicablePercent", Percent(line.Rate)));

        return new XElement(ram + "IncludedSupplyChainTradeLineItem",
            new XElement(ram + "AssociatedDocumentLineDocument",
                new XElement(ram + "LineID", number.ToString(CultureInfo.InvariantCulture))),
            new XElement(ram + "SpecifiedTradeProduct",
                new XElement(ram + "Name", string.IsNullOrWhiteSpace(line.Name) ? "Stay" : line.Name)),
            new XElement(ram + "SpecifiedLineTradeAgreement",
                new XElement(ram + "NetPriceProductTradePrice",
                    new XElement(ram + "ChargeAmount", Money(unit)))),
            new XElement(ram + "SpecifiedLineTradeDelivery",
                new XElement(ram + "BilledQuantity", new XAttribute("unitCode", "C62"), quantity.ToString(CultureInfo.InvariantCulture))),
            new XElement(ram + "SpecifiedLineTradeSettlement",
                tax,
                new XElement(ram + "SpecifiedTradeSettlementLineMonetarySummation",
                    new XElement(ram + "LineTotalAmount", Money(line.Net)))));
    }

    private static XElement TradeTax(XNamespace ram, ExportTax tax)
    {
        var element = new XElement(ram + "ApplicableTradeTax",
            new XElement(ram + "CalculatedAmount", Money(tax.Tax)),
            new XElement(ram + "TypeCode", "VAT"));
        if (!string.IsNullOrWhiteSpace(tax.ExemptionReason) && NeedsReason(tax.Category))
            element.Add(new XElement(ram + "ExemptionReason", tax.ExemptionReason));
        element.Add(new XElement(ram + "BasisAmount", Money(tax.Basis)));
        element.Add(new XElement(ram + "CategoryCode", tax.Category));
        element.Add(new XElement(ram + "RateApplicablePercent", Percent(tax.Rate)));
        return element;
    }

    private static XElement Party(
        XNamespace ram,
        string name,
        BillingPartySnapshotStorage? party,
        string? contactName = null,
        string? contactPhone = null,
        string? contactEmail = null,
        string? electronicAddress = null,
        string? taxNumberFallback = null,
        bool includeElectronicAddress = false)
    {
        var address = new XElement(ram + "PostalTradeAddress");
        if (!string.IsNullOrWhiteSpace(party?.PostalCode))
            address.Add(new XElement(ram + "PostcodeCode", party.PostalCode));
        var street = string.Join(" ", new[] { party?.Street, party?.StreetNumber }.Where(part => !string.IsNullOrWhiteSpace(part)));
        if (!string.IsNullOrWhiteSpace(street))
            address.Add(new XElement(ram + "LineOne", street));
        if (!string.IsNullOrWhiteSpace(party?.City))
            address.Add(new XElement(ram + "CityName", party.City));
        address.Add(new XElement(ram + "CountryID", Country(party?.Country)));

        var element = new XElement(ram + name,
            new XElement(ram + "Name", party?.Name ?? ""));

        if (!string.IsNullOrWhiteSpace(contactName) || !string.IsNullOrWhiteSpace(contactPhone) || !string.IsNullOrWhiteSpace(contactEmail))
        {
            var contact = new XElement(ram + "DefinedTradeContact");
            if (!string.IsNullOrWhiteSpace(contactName))
                contact.Add(new XElement(ram + "PersonName", contactName.Trim()));
            if (!string.IsNullOrWhiteSpace(contactPhone))
            {
                contact.Add(new XElement(ram + "TelephoneUniversalCommunication",
                    new XElement(ram + "CompleteNumber", contactPhone.Trim())));
            }
            if (!string.IsNullOrWhiteSpace(contactEmail))
            {
                contact.Add(new XElement(ram + "EmailURIUniversalCommunication",
                    new XElement(ram + "URIID", contactEmail.Trim())));
            }
            element.Add(contact);
        }

        element.Add(address);

        if (includeElectronicAddress && !string.IsNullOrWhiteSpace(electronicAddress))
        {
            element.Add(new XElement(ram + "URIUniversalCommunication",
                new XElement(ram + "URIID", new XAttribute("schemeID", "EM"), electronicAddress.Trim())));
        }

        if (!string.IsNullOrWhiteSpace(party?.VatNumber))
        {
            element.Add(new XElement(ram + "SpecifiedTaxRegistration",
                new XElement(ram + "ID", new XAttribute("schemeID", "VA"), party.VatNumber)));
        }
        else if (!string.IsNullOrWhiteSpace(taxNumberFallback))
        {
            element.Add(new XElement(ram + "SpecifiedTaxRegistration",
                new XElement(ram + "ID", new XAttribute("schemeID", "FC"), taxNumberFallback.Trim())));
        }

        return element;
    }

    private static string ExportCategory(BillingLineStorage line)
        => IsCityTax(line) ? BillingTaxCategory.Exempt : CategoryOrStandard(line.TaxCategory, line.TaxRate);

    private static string ExportCategory(BillingTaxBreakdownStorage row)
        => IsCityTax(row) ? BillingTaxCategory.Exempt : CategoryOrStandard(row.TaxCategory, row.TaxRate);

    private static string CategoryOrStandard(string? category, decimal rate)
    {
        if (string.Equals(category, BillingTaxCategory.CityTax, StringComparison.OrdinalIgnoreCase)
            || string.Equals(category, BillingTaxCategory.OutsideScope, StringComparison.OrdinalIgnoreCase))
            return BillingTaxCategory.Exempt;
        if (!string.IsNullOrWhiteSpace(category) && category.Length <= 2)
            return category;
        return rate > 0 ? BillingTaxCategory.Standard : BillingTaxCategory.Zero;
    }

    private static string? Exemption(BillingLineStorage line)
        => IsCityTax(line) ? line.ExemptionReason ?? BillingTax.CityTaxExemptionReason : line.ExemptionReason;

    private static string? Exemption(BillingTaxBreakdownStorage row)
        => IsCityTax(row) ? row.ExemptionReason ?? BillingTax.CityTaxExemptionReason : row.ExemptionReason;

    private static bool IsCityTax(BillingLineStorage line)
        => line.CityTax || string.Equals(line.TaxCategory, BillingTaxCategory.CityTax, StringComparison.OrdinalIgnoreCase);

    private static bool IsCityTax(BillingTaxBreakdownStorage row)
        => row.CityTax || string.Equals(row.TaxCategory, BillingTaxCategory.CityTax, StringComparison.OrdinalIgnoreCase);

    private static bool NeedsReason(string category)
        => category is BillingTaxCategory.Exempt or BillingTaxCategory.OutsideScope or BillingTaxCategory.ReverseCharge;

    private static string Country(string? value)
    {
        var code = (value ?? "").Trim();
        if (code.Length == 2)
            return code.ToUpperInvariant();
        return code.ToUpperInvariant() switch
        {
            "ITALY" or "ITALIA" => "IT",
            "GERMANY" or "DEUTSCHLAND" => "DE",
            "AUSTRIA" or "ÖSTERREICH" or "OSTERREICH" => "AT",
            "SWITZERLAND" or "SCHWEIZ" or "SUISSE" or "SVIZZERA" => "CH",
            "SPAIN" or "ESPAÑA" or "ESPANA" => "ES",
            "FRANCE" => "FR",
            _ => code.Length == 2 ? code.ToUpperInvariant() : code.ToUpperInvariant()
        };
    }

    private static string Percent(decimal rate)
        => rate.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Money(decimal value)
        => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Compact(string? date)
        => string.IsNullOrWhiteSpace(date) ? "" : date.Replace("-", "", StringComparison.Ordinal);

    private static string Compact(DateOnly date)
        => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static decimal Parse(string? value)
        => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;

    private static DateOnly? ParseDate(string? value)
        => DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private sealed record ExportLine(string Name, decimal Quantity, decimal Net, string Category, decimal Rate, string? ExemptionReason);
    private sealed record ExportTax(string Category, decimal Rate, decimal Basis, decimal Tax, string? ExemptionReason);
}
