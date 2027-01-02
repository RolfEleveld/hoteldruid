using System.Globalization;
using System.Text;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Invoicing;

namespace HotelDruid.Api.Services;

/// <summary>
/// Builds a ZUGFeRD 2.3 / Factur-X 1.0 hybrid PDF/A-3b invoice with the EN 16931 / XRechnung CII XML
/// embedded as factur-x.xml using miPDFlib (Apache-2.0 license, compatible with AGPLv3).
/// </summary>
public static class ZugferdPdfBuilder
{
    private static readonly Lazy<PdfTrueTypeFont> EmbeddedFont = new(LoadEmbeddedTrueTypeFont);

    public static byte[] Build(BillingIssuedSnapshotStorage snapshot, En16931Options? options = null)
    {
        var xml = En16931Invoice.Write(snapshot, options);
        return BuildFromXml(snapshot, xml, options);
    }

    public static byte[] BuildFromXml(BillingIssuedSnapshotStorage snapshot, string ciiXml, En16931Options? options = null)
    {
        var font = EmbeddedFont.Value;
        using var doc = PdfDocument.Create();
        var page = doc.AddPage(); // A4 portrait (595 x 842 pt)
        using (var canvas = page.GetCanvas())
        {
        var currency = string.IsNullOrWhiteSpace(snapshot.Currency) ? "EUR" : snapshot.Currency;
        var invoiceNumber = string.IsNullOrWhiteSpace(snapshot.Number) ? snapshot.DocumentId : snapshot.Number;
        var issueDate = snapshot.IssuedUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dueDate = (options?.DueDate ?? DateOnly.FromDateTime(snapshot.IssuedUtc)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        double y = 795;
        void Line(string text, double size = 10, double x = 48)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            canvas.DrawText(text, font, size, x, y, PdfColor.Black);
            y -= size + 5;
        }

        var title = string.Equals(snapshot.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase) ? "CREDIT NOTE / GUTSCHRIFT" : "INVOICE / RECHNUNG";
        Line($"{title}  {invoiceNumber}", 16);
        y -= 4;
        Line($"Issue Date: {issueDate}   Due Date: {dueDate}   Currency: {currency}", 10);
        if (!string.IsNullOrWhiteSpace(options?.BuyerReference))
            Line($"Buyer Reference / Leitweg-ID: {options.BuyerReference}", 10);

        y -= 8;
        Line("Seller:", 11);
        Line(snapshot.Seller?.Name ?? "Hotel", 10, 60);
        var sellerStreet = string.Join(" ", new[] { snapshot.Seller?.Street, snapshot.Seller?.StreetNumber }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(sellerStreet))
            Line(sellerStreet, 9, 60);
        var sellerCityLine = string.Join(" ", new[] { snapshot.Seller?.PostalCode, snapshot.Seller?.City, snapshot.Seller?.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(sellerCityLine))
            Line(sellerCityLine, 9, 60);
        if (!string.IsNullOrWhiteSpace(snapshot.Seller?.VatNumber))
            Line($"VAT ID: {snapshot.Seller.VatNumber}", 9, 60);
        if (!string.IsNullOrWhiteSpace(options?.SellerTaxNumber))
            Line($"Tax Number: {options.SellerTaxNumber}", 9, 60);
        if (!string.IsNullOrWhiteSpace(options?.SellerIban))
            Line($"IBAN: {options.SellerIban}", 9, 60);

        y -= 8;
        Line("Buyer:", 11);
        Line(snapshot.Payer?.Name ?? "Guest", 10, 60);
        var buyerStreet = string.Join(" ", new[] { snapshot.Payer?.Street, snapshot.Payer?.StreetNumber }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(buyerStreet))
            Line(buyerStreet, 9, 60);
        var buyerCityLine = string.Join(" ", new[] { snapshot.Payer?.PostalCode, snapshot.Payer?.City, snapshot.Payer?.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(buyerCityLine))
            Line(buyerCityLine, 9, 60);
        if (!string.IsNullOrWhiteSpace(snapshot.Payer?.VatNumber))
            Line($"Buyer VAT ID: {snapshot.Payer.VatNumber}", 9, 60);

        y -= 10;
        Line("Line Items:", 11);
        var lines = snapshot.Lines.Count > 0
            ? snapshot.Lines
            : [new BillingLineStorage { Description = "Stay", Net = snapshot.NetTotal, Tax = snapshot.TaxTotal, Gross = snapshot.GrossTotal, TaxCategory = BillingTaxCategory.Standard }];

        foreach (var item in lines)
        {
            if (y < 140) break;
            var desc = string.IsNullOrWhiteSpace(item.Description) ? "Stay" : item.Description;
            var rateText = $"{item.TaxRate.ToString("0.##", CultureInfo.InvariantCulture)}%";
            Line($"{desc}   Net: {item.Net.ToString("F2", CultureInfo.InvariantCulture)} {currency}   VAT ({rateText}): {item.Tax.ToString("F2", CultureInfo.InvariantCulture)}   Gross: {item.Gross.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 9, 60);
        }

        y -= 10;
        Line($"Net Total (BT-109): {snapshot.NetTotal.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 10);
        Line($"VAT Total (BT-110): {snapshot.TaxTotal.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 10);
        if (snapshot.CityTaxTotal != 0m)
            Line($"City Tax: {snapshot.CityTaxTotal.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 10);
        var grandTotal = snapshot.GrossTotal + snapshot.CityTaxTotal;
        Line($"Grand Total (BT-112): {grandTotal.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 11);
        var duePayable = grandTotal - snapshot.PrepaidAmount;
        if (snapshot.PrepaidAmount != 0m)
            Line($"Prepaid Amount (BT-113): {snapshot.PrepaidAmount.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 10);
        Line($"Amount Due (BT-115): {duePayable.ToString("F2", CultureInfo.InvariantCulture)} {currency}", 11);
        if (!string.IsNullOrWhiteSpace(options?.PaymentTermsDescription))
            Line($"Payment Terms: {options.PaymentTermsDescription}", 9);

        }

        var profile = options?.XRechnungProfile == true ? FacturXProfile.XRechnung : FacturXProfile.EN16931;
        var xmlBytes = Encoding.UTF8.GetBytes(ciiXml);
        FacturX.Attach(doc, xmlBytes, profile, "factur-x.xml");

        using var ms = new MemoryStream();
        doc.Save(ms);
        return ms.ToArray();
    }

    private static PdfTrueTypeFont LoadEmbeddedTrueTypeFont()
    {
        string[] candidates =
        [
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
            "/usr/share/fonts/TTF/DejaVuSans.ttf",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "arial.ttf"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "segoeui.ttf"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "calibri.ttf"),
            "/System/Library/Fonts/Supplemental/Arial.ttf"
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return PdfTrueTypeFont.FromFile(path);
        }

        throw new InvalidOperationException("No TrueType font found on system for PDF/A-3b ZUGFeRD embedding.");
    }
}
