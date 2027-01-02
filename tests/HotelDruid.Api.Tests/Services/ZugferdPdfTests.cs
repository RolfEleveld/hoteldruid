using System.Diagnostics;
using System.Text;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Compliance.Germany;
using MiPdf;
using MiPdf.Invoicing;
using MiPdf.PdfA;

namespace HotelDruid.Api.Tests.Services;

public sealed class ZugferdPdfTests
{
    private static BillingIssuedSnapshotStorage SampleGermanInvoice() => new()
    {
        DocumentId = "doc-zugferd-1",
        Number = "RE-2027-0042",
        Type = BillingDocumentType.Invoice,
        Currency = "EUR",
        IssuedUtc = new DateTime(2027, 4, 10, 12, 0, 0, DateTimeKind.Utc),
        ArrivalDate = new DateOnly(2027, 4, 8),
        DepartureDate = new DateOnly(2027, 4, 10),
        NetTotal = 200m,
        TaxTotal = 14m,
        GrossTotal = 214m,
        CityTaxTotal = 0m,
        PrepaidAmount = 0m,
        Seller = new BillingPartySnapshotStorage
        {
            Name = "Hotel Spree GmbH",
            Street = "Unter den Linden",
            StreetNumber = "10",
            PostalCode = "10117",
            City = "Berlin",
            Country = "DE",
            VatNumber = "DE123456789",
            Email = "billing@hotelspree.de"
        },
        Payer = new BillingPartySnapshotStorage
        {
            Name = "Musterfirma AG",
            Street = "Friedrichstrasse",
            StreetNumber = "55",
            PostalCode = "10117",
            City = "Berlin",
            Country = "DE",
            Email = "ap@musterfirma.de"
        },
        Lines =
        [
            new BillingLineStorage
            {
                Description = "Accommodation 2 nights",
                Quantity = 2,
                Net = 200m,
                Tax = 14m,
                Gross = 214m,
                TaxCategory = BillingTaxCategory.Standard,
                TaxRate = 7m
            }
        ]
    };

    [Theory]
    [InlineData(false, FacturXProfile.EN16931)]
    [InlineData(true, FacturXProfile.XRechnung)]
    public void ZugferdPdfBuilder_creates_valid_pdfa3b_with_embedded_cii_xml_and_visible_consistency(bool xrechnung, FacturXProfile expectedProfile)
    {
        var snapshot = SampleGermanInvoice();
        var options = new En16931Options(
            XRechnungProfile: xrechnung,
            BuyerReference: "04011000-12345-03",
            SellerContactName: "Rezeption",
            SellerContactPhone: "+49 30 123456",
            SellerContactEmail: "billing@hotelspree.de",
            SellerElectronicAddress: "billing@hotelspree.de",
            BuyerElectronicAddress: "ap@musterfirma.de",
            SellerTaxNumber: "12/345/67890",
            SellerIban: "DE89370400440532013000",
            PaymentTermsDescription: "Payable within 14 days",
            DueDate: new DateOnly(2027, 4, 24));

        var expectedXml = En16931Invoice.Write(snapshot, options);
        var pdfBytes = ZugferdPdfBuilder.BuildFromXml(BillingEndpoints.ToComplianceInvoiceView(snapshot), expectedXml, new ComplianceInvoiceRenderOptions(
            XRechnungProfile: options.XRechnungProfile,
            BuyerReference: options.BuyerReference,
            SellerTaxNumber: options.SellerTaxNumber,
            SellerIban: options.SellerIban,
            PaymentTermsDescription: options.PaymentTermsDescription,
            DueDate: options.DueDate));

        var contributed = Assert.Single(new GermanyCompliancePack().GetDocumentRenderers(), r => r.Format == "zugferd");
        var contributedBytes = contributed.Render(new ComplianceDocumentRenderRequest(
            BillingEndpoints.ToComplianceInvoiceView(snapshot), expectedXml, new ComplianceInvoiceRenderOptions(
                XRechnungProfile: options.XRechnungProfile,
                BuyerReference: options.BuyerReference,
                SellerTaxNumber: options.SellerTaxNumber,
                SellerIban: options.SellerIban,
                PaymentTermsDescription: options.PaymentTermsDescription,
                DueDate: options.DueDate)));
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(contributedBytes, 0, 5));
        using (var contributedDoc = PdfDocument.Open(contributedBytes))
        {
            Assert.Equal(expectedProfile, FacturX.GetProfile(contributedDoc));
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(FacturX.GetInvoiceXml(contributedDoc)!));
        }

        Assert.True(pdfBytes.Length > 1000);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));

        using var doc = PdfDocument.Open(pdfBytes);

        // 1. PDF/A-3b conformance check
        var pdfaIssues = doc.CheckPdfA(PdfAConformance.PdfA3B);
        Assert.True(pdfaIssues.Count == 0, string.Join("; ", pdfaIssues));

        // 2. Factur-X / ZUGFeRD profile in XMP metadata
        Assert.Equal(expectedProfile, FacturX.GetProfile(doc));

        // 3. Embedded factur-x.xml matches EN 16931 CII XML byte-for-byte
        var extracted = FacturX.GetInvoiceXml(doc);
        Assert.NotNull(extracted);
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(extracted!));

        // 4. Visual-to-XML consistency (invoice number, dates, totals, VAT ID, IBAN all visible in PDF)
        var findings = FacturX.CheckConsistency(doc);
        Assert.Empty(findings);

        // 5. Independent veraPDF PDF/A-3b validation whenever VERAPDF_CLI is provided (always set in Linux CI)
        var verapdfCli = Environment.GetEnvironmentVariable("VERAPDF_CLI");
        if (!string.IsNullOrWhiteSpace(verapdfCli) && File.Exists(verapdfCli))
        {
            var pdfFolder = Path.Combine(Path.GetTempPath(), "verapdf-zugferd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pdfFolder);
            var pdfPath = Path.Combine(pdfFolder, xrechnung ? "xrechnung-zugferd.pdf" : "en16931-zugferd.pdf");
            File.WriteAllBytes(pdfPath, pdfBytes);
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = verapdfCli,
                    ArgumentList = { "--flavour", "3b", "--format", "text", pdfPath },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(start) ?? throw new InvalidOperationException("veraPDF did not start.");
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                Assert.True(proc.ExitCode == 0 && stdout.Contains("PASS", StringComparison.OrdinalIgnoreCase),
                    $"veraPDF PDF/A-3b validation failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
            }
            finally
            {
                try { Directory.Delete(pdfFolder, recursive: true); } catch { }
            }
        }

        // 6. Independent KoSIT XRechnung 3.0.2 validation of the embedded factur-x.xml (always set in Linux & Windows CI)
        var kositJar = Environment.GetEnvironmentVariable("KOSIT_VALIDATOR_JAR");
        var kositDir = Environment.GetEnvironmentVariable("KOSIT_XRECHNUNG_DIR");
        if (xrechnung && !string.IsNullOrWhiteSpace(kositJar) && File.Exists(kositJar)
            && !string.IsNullOrWhiteSpace(kositDir) && Directory.Exists(kositDir))
        {
            var scenariosXml = Path.Combine(kositDir, "scenarios.xml");
            Assert.True(File.Exists(scenariosXml), "KoSIT scenarios.xml missing in " + kositDir);
            var xmlFolder = Path.Combine(Path.GetTempPath(), "kosit-zugferd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(xmlFolder);
            var xmlPath = Path.Combine(xmlFolder, "factur-x.xml");
            File.WriteAllBytes(xmlPath, extracted!);
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = "java",
                    ArgumentList = { "-jar", kositJar, "-s", scenariosXml, "-r", kositDir, xmlPath },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(start) ?? throw new InvalidOperationException("Java did not start.");
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                Assert.True(proc.ExitCode == 0,
                    $"KoSIT validation of embedded factur-x.xml failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
            }
            finally
            {
                try { Directory.Delete(xmlFolder, recursive: true); } catch { }
            }
        }
    }
}

public sealed class CoreApiDependencyTests
{
    [Fact]
    public void Core_api_assemblies_do_not_reference_miPDFlib()
    {
        foreach (var assembly in new[] { typeof(BillingEndpoints).Assembly, typeof(ComplianceInvoiceView).Assembly })
        {
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => string.Equals(a.Name, "MiPdf", StringComparison.OrdinalIgnoreCase));
        }
        Assert.Null(typeof(BillingEndpoints).Assembly.GetType("HotelDruid.Api.Services.ZugferdPdfBuilder"));
        Assert.DoesNotContain(typeof(BillingEndpoints).Assembly.GetManifestResourceNames(), n => n.Contains("DejaVu", StringComparison.OrdinalIgnoreCase));
    }
}
