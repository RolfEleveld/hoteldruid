using System.Globalization;
using System.Xml.Linq;

namespace HotelDruid.Api.Services;

/// <summary>
/// A structured invoice in the EN 16931 Cross-Industry Invoice syntax.
/// Germany accepts this family (XRechnung and ZUGFeRD). France uses the same syntax as Factur-X.
/// Italy's FatturaPA and Austria's ebInterface are different files. This does not replace them.
/// </summary>
public static class En16931Invoice
{
    public static string Write(HotelDruid.Api.Models.BillingIssuedSnapshotStorage snapshot)
    {
        var ctx = new DocumentContext
        {
            InvoiceNumber = snapshot.Number ?? "",
            DocumentToday = snapshot.IssuedUtc.ToString("yyyy-MM-dd"),
            BookingDepartureDate = snapshot.IssuedUtc.ToString("yyyy-MM-dd"),
            InvoiceCurrency = snapshot.Currency ?? "EUR",
            InvoiceTotalAmount = BillingMoney.Format(snapshot.GrossTotal, snapshot.Currency),
            InvoiceTotalDue = BillingMoney.Format(snapshot.GrossTotal, snapshot.Currency),
            HotelName = snapshot.Seller?.Name ?? "",
            HotelCity = snapshot.Seller?.City ?? "",
            HotelVatNumber = snapshot.Seller?.VatNumber ?? "",
            ClientFullName = snapshot.Payer?.Name ?? "",
            ClientCity = snapshot.Payer?.City ?? "",
            ClientVatNumber = snapshot.Payer?.VatNumber ?? "",
            Costs = snapshot.Lines.Select(line => new CostContextRow
            {
                Description = line.Description ?? "Stay",
                Amount = BillingMoney.Format(line.Net, snapshot.Currency)
            }).ToList(),
            Taxes = snapshot.TaxBreakdown.Where(row => !row.CityTax).Select(row => new TaxContextRow
            {
                Rate = row.TaxRate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                Net = BillingMoney.Format(row.Net, snapshot.Currency),
                Tax = BillingMoney.Format(row.Tax, snapshot.Currency),
                Gross = BillingMoney.Format(row.Gross, snapshot.Currency)
            }).ToList()
        };
        return Write(ctx);
    }

    public static string Write(DocumentContext ctx)
    {
        XNamespace rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
        XNamespace ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
        XNamespace udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";

        var lines = ctx.Costs.Count > 0
            ? ctx.Costs.Select((cost, index) => Line(ram, index + 1, cost.Description, cost.Amount, ctx.Taxes.FirstOrDefault()?.Rate)).ToList()
            : [Line(ram, 1, "Stay", ctx.InvoiceTotalAmount, ctx.Taxes.FirstOrDefault()?.Rate)];

        var taxes = ctx.Taxes.Count > 0
            ? ctx.Taxes.Select(tax => TradeTax(ram, tax.Rate, tax.Net, tax.Tax)).ToList()
            : [TradeTax(ram, "0", ctx.InvoiceTotalAmount, "0.00")];

        var net = Sum(ctx.Taxes.Select(tax => tax.Net), ctx.InvoiceTotalAmount);
        var tax = Sum(ctx.Taxes.Select(tax => tax.Tax), "0.00");
        var gross = Sum(ctx.Taxes.Select(tax => tax.Gross), ctx.InvoiceTotalAmount);

        var document = new XElement(rsm + "CrossIndustryInvoice",
            new XAttribute(XNamespace.Xmlns + "rsm", rsm),
            new XAttribute(XNamespace.Xmlns + "ram", ram),
            new XAttribute(XNamespace.Xmlns + "udt", udt),
            new XElement(rsm + "ExchangedDocumentContext",
                new XElement(ram + "GuidelineSpecifiedDocumentContextParameter",
                    new XElement(ram + "ID", "urn:cen.eu:en16931:2017"))),
            new XElement(rsm + "ExchangedDocument",
                new XElement(ram + "ID", ctx.InvoiceNumber),
                new XElement(ram + "TypeCode", "380"),
                new XElement(ram + "IssueDateTime",
                    new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(ctx.DocumentToday)))),
            new XElement(rsm + "SupplyChainTradeTransaction",
                lines,
                new XElement(ram + "ApplicableHeaderTradeAgreement",
                    Party(ram, "SellerTradeParty", ctx.HotelName, ctx.HotelCity, ctx.HotelVatNumber),
                    Party(ram, "BuyerTradeParty", ctx.ClientFullName, ctx.ClientCity, ctx.ClientVatNumber)),
                new XElement(ram + "ApplicableHeaderTradeDelivery",
                    new XElement(ram + "ActualDeliverySupplyChainEvent",
                        new XElement(ram + "OccurrenceDateTime",
                            new XElement(udt + "DateTimeString", new XAttribute("format", "102"), Compact(ctx.BookingDepartureDate))))),
                new XElement(ram + "ApplicableHeaderTradeSettlement",
                    new XElement(ram + "InvoiceCurrencyCode", string.IsNullOrWhiteSpace(ctx.InvoiceCurrency) ? "EUR" : ctx.InvoiceCurrency),
                    taxes,
                    new XElement(ram + "SpecifiedTradeSettlementHeaderMonetarySummation",
                        new XElement(ram + "LineTotalAmount", net),
                        new XElement(ram + "TaxBasisTotalAmount", net),
                        new XElement(ram + "TaxTotalAmount", new XAttribute("currencyID", Currency(ctx)), tax),
                        new XElement(ram + "GrandTotalAmount", gross),
                        new XElement(ram + "DuePayableAmount", Money(ctx.InvoiceTotalDue))))));

        return new XDocument(new XDeclaration("1.0", "utf-8", null), document).ToString();
    }

    private static XElement Line(XNamespace ram, int number, string? name, string? amount, string? rate)
        => new(ram + "IncludedSupplyChainTradeLineItem",
            new XElement(ram + "AssociatedDocumentLineDocument",
                new XElement(ram + "LineID", number.ToString(CultureInfo.InvariantCulture))),
            new XElement(ram + "SpecifiedTradeProduct",
                new XElement(ram + "Name", string.IsNullOrWhiteSpace(name) ? "Stay" : name)),
            new XElement(ram + "SpecifiedLineTradeAgreement",
                new XElement(ram + "NetPriceProductTradePrice",
                    new XElement(ram + "ChargeAmount", Money(amount)))),
            new XElement(ram + "SpecifiedLineTradeDelivery",
                new XElement(ram + "BilledQuantity", new XAttribute("unitCode", "C62"), "1")),
            new XElement(ram + "SpecifiedLineTradeSettlement",
                new XElement(ram + "ApplicableTradeTax",
                    new XElement(ram + "TypeCode", "VAT"),
                    new XElement(ram + "CategoryCode", Category(rate)),
                    new XElement(ram + "RateApplicablePercent", Percent(rate))),
                new XElement(ram + "SpecifiedTradeSettlementLineMonetarySummation",
                    new XElement(ram + "LineTotalAmount", Money(amount)))));

    private static XElement TradeTax(XNamespace ram, string? rate, string? basis, string? amount)
        => new(ram + "ApplicableTradeTax",
            new XElement(ram + "CalculatedAmount", Money(amount)),
            new XElement(ram + "TypeCode", "VAT"),
            new XElement(ram + "BasisAmount", Money(basis)),
            new XElement(ram + "CategoryCode", Category(rate)),
            new XElement(ram + "RateApplicablePercent", Percent(rate)));

    private static XElement Party(XNamespace ram, string name, string? partyName, string? city, string? vat)
        => new(ram + name,
            new XElement(ram + "Name", partyName ?? ""),
            new XElement(ram + "PostalTradeAddress",
                new XElement(ram + "CityName", city ?? "")),
            new XElement(ram + "SpecifiedTaxRegistration",
                new XElement(ram + "ID", new XAttribute("schemeID", "VA"), vat ?? "")));

    private static string Category(string? rate)
        => decimal.TryParse(rate, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0
            ? "S"
            : "O";

    private static string Percent(string? rate)
        => decimal.TryParse(rate, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value.ToString("0.##", CultureInfo.InvariantCulture)
            : "0";

    private static string Money(string? amount)
        => decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value.ToString("0.00", CultureInfo.InvariantCulture)
            : "0.00";

    private static string Sum(IEnumerable<string> amounts, string fallback)
    {
        decimal total = 0;
        var any = false;
        foreach (var amount in amounts)
        {
            if (decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            {
                total += value;
                any = true;
            }
        }
        return any ? total.ToString("0.00", CultureInfo.InvariantCulture) : Money(fallback);
    }

    private static string Compact(string? date)
        => string.IsNullOrWhiteSpace(date) ? "" : date.Replace("-", "", StringComparison.Ordinal);

    private static string Currency(DocumentContext ctx)
        => string.IsNullOrWhiteSpace(ctx.InvoiceCurrency) ? "EUR" : ctx.InvoiceCurrency;
}
