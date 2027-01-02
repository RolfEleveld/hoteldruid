using System.Diagnostics;
using System.Xml.Linq;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Services;

public sealed class En16931ExportTests
{
    [Fact]
    public void Room_and_city_tax_export_the_same_grand_total_and_amount_due()
    {
        var xml = En16931Invoice.Write(Snapshot(
            lines:
            [
                Line("Room", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m),
                CityTax(2.50m)
            ]));
        var document = XDocument.Parse(xml);
        XNamespace ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
        Assert.Equal("102.50", Value(document, ram + "GrandTotalAmount"));
        Assert.Equal("102.50", Value(document, ram + "DuePayableAmount"));
        Assert.Equal("93.41", Value(document, ram + "TaxBasisTotalAmount"));
        Assert.Equal("9.09", Value(document, ram + "TaxTotalAmount"));
    }

    [Theory]
    [InlineData("single")]
    [InlineData("mixed")]
    [InlineData("city")]
    [InlineData("prepaid")]
    [InlineData("recipient")]
    [InlineData("multiroom")]
    [InlineData("credit")]
    public void Generated_cii_passes_the_official_schematron(string scenario)
    {
        var xml = En16931Invoice.Write(scenario switch
        {
            "mixed" => Snapshot(
            [
                Line("Room", 100m, 3.80m, 103.80m, BillingTaxCategory.Standard, 3.8m),
                Line("Breakfast", 50m, 4.05m, 54.05m, BillingTaxCategory.Standard, 8.1m)
            ]),
            "city" => Snapshot(
            [
                Line("Room", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m),
                CityTax(2.50m)
            ]),
            "prepaid" => Snapshot(
            [
                Line("Room", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m)
            ], prepaid: 40m),
            "recipient" => RecipientSnapshot(),
            "multiroom" => Snapshot(
            [
                Line("Room 101 · Ada · 2026-06-10–2026-06-12 · Stay", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m),
                Line("Room 202 · Bea · 2026-06-10–2026-06-12 · Stay", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m)
            ]),
            "credit" => CreditSnapshot(),
            _ => Snapshot(
            [
                Line("Room", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m)
            ])
        });

        var failures = Validate(xml);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData("single")]
    [InlineData("mixed")]
    [InlineData("city")]
    [InlineData("prepaid")]
    [InlineData("credit")]
    public void Generated_xrechnung_cii_passes_official_kosit_validator(string scenario)
    {
        var snapshot = scenario switch
        {
            "mixed" => GermanSnapshot(
            [
                Line("Übernachtung (7% USt)", 100m, 7.00m, 107.00m, BillingTaxCategory.Standard, 7m),
                Line("Frühstück (19% USt)", 20m, 3.80m, 23.80m, BillingTaxCategory.Standard, 19m)
            ]),
            "city" => GermanSnapshot(
            [
                Line("Übernachtung", 100m, 7.00m, 107.00m, BillingTaxCategory.Standard, 7m),
                CityTax(7.50m)
            ]),
            "prepaid" => GermanSnapshot(
            [
                Line("Übernachtung", 100m, 7.00m, 107.00m, BillingTaxCategory.Standard, 7m)
            ], prepaid: 30m),
            "credit" => GermanCreditSnapshot(),
            _ => GermanSnapshot(
            [
                Line("Übernachtung", 100m, 7.00m, 107.00m, BillingTaxCategory.Standard, 7m)
            ])
        };

        var options = new En16931Options(
            XRechnungProfile: true,
            BuyerReference: "991-12345-67",
            SellerContactName: "Rezeption Hotel Lindenhof",
            SellerContactPhone: "+49 30 1234567",
            SellerContactEmail: "rezeption@hotel-lindenhof.example",
            SellerElectronicAddress: "rezeption@hotel-lindenhof.example",
            BuyerElectronicAddress: "buchhaltung@musterfirma.example",
            PaymentMeansCode: "58",
            SellerIban: "DE89370400440532013000",
            PaymentTermsDescription: "Zahlbar innerhalb von 14 Tagen ohne Abzug.",
            DueDate: new DateOnly(2026, 6, 29));

        var xml = En16931Invoice.Write(snapshot, options);

        // Always verify XRechnung 3.0 header & BR-DE structure
        Assert.Contains(En16931Invoice.XRechnung30GuidelineId, xml);
        Assert.Contains("<ram:BuyerReference>991-12345-67</ram:BuyerReference>", xml);
        Assert.Contains("<ram:DefinedTradeContact>", xml);

        // Also validate against EN 16931 CII Schematron
        var enFailures = Validate(xml);
        Assert.True(enFailures.Count == 0, "EN 16931 Schematron failed: " + string.Join(Environment.NewLine, enFailures));

        // Run official KoSIT validator + XRechnung 3.0.2 configuration whenever provided (always set in CI)
        var kositJar = Environment.GetEnvironmentVariable("KOSIT_VALIDATOR_JAR");
        var kositDir = Environment.GetEnvironmentVariable("KOSIT_XRECHNUNG_DIR");
        if (string.IsNullOrWhiteSpace(kositJar) || !File.Exists(kositJar) || string.IsNullOrWhiteSpace(kositDir) || !Directory.Exists(kositDir))
            return;

        var scenariosXml = Path.Combine(kositDir, "scenarios.xml");
        Assert.True(File.Exists(scenariosXml), "KoSIT scenarios.xml missing in " + kositDir);

        var folder = Path.Combine(Path.GetTempPath(), "kosit-xr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var invoicePath = Path.Combine(folder, $"xrechnung-{scenario}.xml");
        File.WriteAllText(invoicePath, xml);
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "java",
                ArgumentList = { "-jar", kositJar, "-s", scenariosXml, "-r", kositDir, invoicePath },
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Java did not start.");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"KoSIT XRechnung validator failed (exit {process.ExitCode}) for '{scenario}': " + Environment.NewLine + stdout + Environment.NewLine + stderr);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    private static BillingIssuedSnapshotStorage GermanSnapshot(List<BillingLineStorage> lines, decimal prepaid = 0)
    {
        var snap = Snapshot(lines, prepaid);
        snap.Seller = Party("Hotel Lindenhof Berlin GmbH", "Unter den Linden 10", "10117", "Berlin", "DE", "DE123456789");
        snap.Seller.Email = "rezeption@hotel-lindenhof.example";
        snap.Payer = Party("Musterfirma GmbH", "Friedrichstraße 50", "10117", "Berlin", "DE", "DE987654321");
        snap.Payer.Email = "buchhaltung@musterfirma.example";
        return snap;
    }

    private static BillingIssuedSnapshotStorage GermanCreditSnapshot()
    {
        var snap = GermanSnapshot([Line("Übernachtung", 100m, 7.00m, 107.00m, BillingTaxCategory.Standard, 7m)]);
        snap.Type = BillingDocumentType.CreditNote;
        snap.Number = "2026-GS-00001";
        snap.RelatedNumber = "2026-00042";
        snap.RelatedDocumentId = "inv-1";
        snap.RelationType = BillingRelationType.CreditOf;
        return snap;
    }

    private static BillingIssuedSnapshotStorage CreditSnapshot()
    {
        var snapshot = Snapshot(
        [
            Line("Room", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m)
        ]);
        snapshot.Type = BillingDocumentType.CreditNote;
        snapshot.Number = "2026-CN-00001";
        snapshot.RelatedNumber = "2026-00042";
        snapshot.RelatedDocumentId = "inv-1";
        snapshot.RelationType = BillingRelationType.CreditOf;
        return snapshot;
    }

    private static BillingIssuedSnapshotStorage RecipientSnapshot()
    {
        var snapshot = Snapshot(
        [
            Line("Room", 90.91m, 9.09m, 100m, BillingTaxCategory.Standard, 10m)
        ]);
        snapshot.InvoiceRecipient = Party("Ufficio Riceve", "Via Po 4", "10100", "Torino", "IT", null);
        return snapshot;
    }

    private static BillingIssuedSnapshotStorage Snapshot(List<BillingLineStorage> lines, decimal prepaid = 0)
    {
        var currency = "EUR";
        var breakdown = BillingTax.Breakdown(lines, currency, currency, 1m);
        return new BillingIssuedSnapshotStorage
        {
            Number = "2026-00042",
            IssuedUtc = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            Currency = currency,
            BaseCurrency = currency,
            Lines = lines,
            TaxBreakdown = breakdown,
            NetTotal = lines.Where(line => !line.CityTax).Sum(line => line.Net),
            TaxTotal = lines.Sum(line => line.Tax),
            CityTaxTotal = lines.Where(line => line.CityTax).Sum(line => line.Gross),
            GrossTotal = lines.Sum(line => line.Gross),
            PrepaidAmount = prepaid,
            ArrivalDate = new DateOnly(2026, 6, 10),
            DepartureDate = new DateOnly(2026, 6, 12),
            Seller = Party("Hotel Test", "Via Roma 1", "00100", "Roma", "IT", "IT12345678901"),
            Payer = Party("Pat Guest", "Via Milano 2", "20100", "Milano", "IT", null)
        };
    }

    private static BillingLineStorage Line(string description, decimal net, decimal tax, decimal gross, string category, decimal rate)
        => new()
        {
            Description = description,
            Quantity = 1,
            UnitAmount = net,
            Net = net,
            Tax = tax,
            Gross = gross,
            TaxCategory = category,
            TaxRate = rate
        };

    private static BillingLineStorage CityTax(decimal amount)
        => new()
        {
            Description = "City tax",
            Quantity = 1,
            UnitAmount = amount,
            Net = amount,
            Tax = 0,
            Gross = amount,
            TaxCategory = BillingTaxCategory.CityTax,
            TaxRate = 0,
            ExemptionReason = BillingTax.CityTaxExemptionReason,
            CityTax = true
        };

    private static BillingPartySnapshotStorage Party(string name, string street, string postal, string city, string country, string? vat)
        => new()
        {
            Name = name,
            Street = street,
            PostalCode = postal,
            City = city,
            Country = country,
            VatNumber = vat
        };

    private static string? Value(XDocument document, XName name)
        => document.Descendants(name).FirstOrDefault()?.Value;

    private static List<string> Validate(string xml)
    {
        var jar = Environment.GetEnvironmentVariable("SAXON_HE_JAR");
        Assert.False(string.IsNullOrWhiteSpace(jar) || !File.Exists(jar), "SAXON_HE_JAR must point at the Saxon-HE jar so the EN 16931 schematron can run.");
        var xslt = Path.Combine(AppContext.BaseDirectory, "En16931", "EN16931-CII-validation.xslt");
        Assert.True(File.Exists(xslt), "The vendored EN 16931 CII stylesheet is missing.");

        var folder = Path.Combine(Path.GetTempPath(), "en16931-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var invoice = Path.Combine(folder, "invoice.xml");
        var report = Path.Combine(folder, "report.xml");
        File.WriteAllText(invoice, xml);
        try
        {
            var resolver = Path.Combine(Path.GetDirectoryName(jar!)!, "xmlresolver.jar");
            Assert.True(File.Exists(resolver), "xmlresolver.jar must sit beside the Saxon-HE jar.");
            var start = new ProcessStartInfo
            {
                FileName = "java",
                ArgumentList =
                {
                    "-cp", jar + Path.PathSeparator + resolver,
                    "net.sf.saxon.Transform",
                    "-s:" + invoice,
                    "-xsl:" + xslt,
                    "-o:" + report
                },
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Java did not start.");
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
            var reportDocument = XDocument.Load(report);
            XNamespace svrl = "http://purl.oclc.org/dsdl/svrl";
            return reportDocument.Descendants(svrl + "failed-assert")
                .Select(item => (item.Attribute("id")?.Value ?? "rule") + ": " + item.Element(svrl + "text")?.Value?.Trim())
                .ToList();
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }
}
