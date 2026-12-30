using System.Reflection;
using HotelDruid.Api.Services;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Services;

public sealed class BillingTemplateRenderTests
{
    [Theory]
    [InlineData("invoice", "Invoice", "VAT", "City tax", "Company", "Issued")]
    [InlineData("fattura", "Fattura", "IVA", "Imposta di soggiorno", "Azienda", "Emessa")]
    [InlineData("factura", "Factura", "IVA", "Tasa turística", "Empresa", "Emitida")]
    [InlineData("rechnung", "Rechnung", "MwSt", "Kurtaxe", "Firma", "Ausgestellt")]
    public void Issued_invoice_templates_render_localized_billing_fields(
        string template, string title, string vatLabel, string cityLabel, string kind, string state)
    {
        var html = System.Net.WebUtility.HtmlDecode(Render(template));
        Assert.DoesNotContain("{{", html);
        Assert.Contains(title, html);
        Assert.Contains(vatLabel, html);
        Assert.Contains(cityLabel, html);
        Assert.Contains(kind, html);
        Assert.Contains(state, html);
        Assert.Contains("Acme GmbH", html);
        Assert.Contains("DE123", html);
        Assert.Contains("ABCDEFG", html);
        Assert.Contains("Ufficio Riceve", html);
        Assert.Contains("40.00", html);
        Assert.Contains("3.8", html);
        Assert.Contains("8.1", html);
        Assert.Contains("2026-06-10", html);
        Assert.Contains("2026-06-12", html);
        Assert.DoesNotContain("SDI: <br>", html);
    }

    private static string Render(string template)
    {
        var assembly = typeof(DocumentRenderService).Assembly;
        using var stream = assembly.GetManifestResourceStream($"HotelDruid.Api.Resources.Templates.{template}.html")
            ?? throw new InvalidOperationException("Missing template " + template);
        using var reader = new StreamReader(stream);
        var document = new BillingDocumentDto(
            Type: BillingDocumentType.Invoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00042",
            Currency: "EUR",
            GrossTotal: 160.35m,
            PrepaidAmount: 40m,
            IssuedUtc: new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            ArrivalDate: new DateOnly(2026, 6, 10),
            DepartureDate: new DateOnly(2026, 6, 12),
            Payer: new BillingPartySnapshotDto(
                Name: "Acme GmbH",
                Street: "Via Roma",
                City: "Milano",
                Country: "IT",
                VatNumber: "DE123",
                SdiCode: "ABCDEFG",
                Kind: BillingPartyKind.Company,
                Language: "en"),
            InvoiceRecipient: new BillingPartySnapshotDto(Name: "Ufficio Riceve", Street: "Via Po", City: "Torino", Country: "IT"),
            Lines:
            [
                new BillingLineDto("Room", Net: 100, Tax: 3.80m, Gross: 103.80m, TaxCategory: "S", TaxRate: 3.8m),
                new BillingLineDto("Breakfast", Net: 50, Tax: 4.05m, Gross: 54.05m, TaxCategory: "S", TaxRate: 8.1m),
                new BillingLineDto("City tax", Net: 2.50m, Gross: 2.50m, TaxCategory: "CityTax", CityTax: true, ExemptionReason: BillingTax.CityTaxExemptionReason)
            ],
            TaxBreakdown:
            [
                new BillingTaxBreakdownDto("S", 3.8m, 100, 3.80m, 103.80m),
                new BillingTaxBreakdownDto("S", 8.1m, 50, 4.05m, 54.05m),
                new BillingTaxBreakdownDto("CityTax", 0, 2.50m, 0, 2.50m, BillingTax.CityTaxExemptionReason, CityTax: true)
            ]);

        var context = BillingRender.Overlay(new DocumentContext { DocumentTemplateType = template, InvoiceCurrency = "EUR" }, document, "Bea Booker");
        var renderer = new DocumentRenderService(null!, null!, null!, null!, null!);
        return renderer.RenderHtml(reader.ReadToEnd(), context);
    }
}
