using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HotelDruid.Compliance.Germany;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Germany.Tests;

public sealed class GermanyDeferredTests
{
    private readonly GermanyCompliancePack _pack = new();

    private static ComplianceTaxRateTable DeVatTable() => new()
    {
        CountryCode = "DE",
        MunicipalityKey = "de-vat",
        MunicipalityName = "Deutschland — USt",
        Status = "verify",
        Currency = "EUR",
        Periods =
        [
            new ComplianceTaxRatePeriod
            {
                EffectiveFrom = new DateOnly(2021, 1, 1),
                Rates =
                [
                    new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "7%", RateType = "percentage", Amount = 7m },
                    new ComplianceTaxRateRule { CategoryCode = "standard", Label = "19%", RateType = "percentage", Amount = 19m }
                ]
            }
        ]
    };

    private static SystemConfiguration DeKassenConfig() => new()
    {
        CountryCode = "DE",
        Compliance = new CountryComplianceSettingsDto
        {
            Germany = new GermanyComplianceSettingsDto
            {
                Enabled = true,
                KassenSichV = new GermanyKassenSichVSettingsDto
                {
                    Enabled = true,
                    ClientId = "POS-BERLIN-01",
                    CashRegisterBrand = "Epson",
                    CashRegisterModel = "TM-T88VII-POS",
                    CashRegisterSerialNumber = "HD-SN-2027-01",
                    TaxNumber = "12/345/67890",
                    VatId = "DE123456789",
                    TseSerialNumber = "A1B2C3D4E5F6",
                    TseCertificateId = "BSI-K-TR-0374-2020",
                    AcquisitionDate = "2027-01-15",
                    ElsterRegistrationEnabled = true
                }
            }
        }
    };

    [Fact]
    public void KassenSichV_generates_dsfinvk_23_zip_with_gdpdu_index_xml_csv_tables_and_elster_146a_xml()
    {
        var tempState = Path.Combine(Path.GetTempPath(), "hd-de-dsfinvk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempState);
        try
        {
            var cfg = DeKassenConfig();
            var inv1 = new ComplianceInvoiceCityTaxSnapshot("doc-de-1", "RE-2027-001", new DateOnly(2027, 4, 10), "b1", 0m, "EUR",
                NetTotal: 100m, TaxTotal: 7m, GrossTotal: 107m);
            var inv2 = new ComplianceInvoiceCityTaxSnapshot("doc-de-2", "RE-2027-002", new DateOnly(2027, 4, 10), "b2", 0m, "EUR",
                NetTotal: 200m, TaxTotal: 14m, GrossTotal: 214m);
            var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
                new DateTime(2027, 4, 10, 20, 0, 0, DateTimeKind.Utc), "Hotel Spree", 20, 40, [], [inv1, inv2],
                VatRateTable: DeVatTable(), StateRoot: tempState);

            var dsfinvk = _pack.GenerateObligation(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, ctx);
            Assert.Equal(KassenSichVFormatter.DsfinvkFormat, dsfinvk.Format);
            Assert.Equal("application/zip", dsfinvk.ContentType);
            Assert.EndsWith(".zip", dsfinvk.FileName);
            Assert.NotNull(dsfinvk.BinaryContent);
            Assert.Equal(true, dsfinvk.Summary["providerSimulated"]);
            Assert.Equal(7m, dsfinvk.Summary["vatRatePercent"]);
            Assert.Contains("Kassenbeleg-V1", dsfinvk.Summary["sampleQrPayload"]?.ToString() ?? "");

            // Open ZIP and verify GDPdU index.xml, DTD, and all 13 official CSV tables
            using var ms = new MemoryStream(dsfinvk.BinaryContent!);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entryNames = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("index.xml", entryNames);
            Assert.Contains("gdpdu-01-09-2004.dtd", entryNames);

            var expectedCsvs = new[]
            {
                "cashpointclosing.csv", "location.csv", "cashregister.csv", "tse.csv", "vat.csv",
                "businesscases.csv", "payment.csv", "transactions.csv", "transactions_tse.csv",
                "transactions_vat.csv", "datapayment.csv", "lines.csv", "lines_vat.csv"
            };
            foreach (var csvName in expectedCsvs)
                Assert.Contains(csvName, entryNames);

            // Validate index.xml parses cleanly against the embedded GDPdU DTD
            var extractDir = Path.Combine(tempState, "extracted");
            Directory.CreateDirectory(extractDir);
            zip.ExtractToDirectory(extractDir);
            var dtdErrors = new List<string>();
            var readerSettings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                ValidationType = ValidationType.DTD,
                XmlResolver = new XmlUrlResolver()
            };
            readerSettings.ValidationEventHandler += (_, e) => dtdErrors.Add(e.Message);
            using (var reader = XmlReader.Create(Path.Combine(extractDir, "index.xml"), readerSettings))
            {
                while (reader.Read()) { }
            }
            Assert.Empty(dtdErrors);

            // Verify cashregister.csv contains configured brand/model (no HotelDruid placeholder)
            var cashRegText = File.ReadAllText(Path.Combine(extractDir, "cashregister.csv"), Encoding.UTF8);
            Assert.Contains("Epson;TM-T88VII-POS;HD-SN-2027-01", cashRegText);

            // Verify transactions_tse.csv has strictly monotonic signature counters 1 and 2
            var tseLines = File.ReadAllLines(Path.Combine(extractDir, "transactions_tse.csv"), Encoding.UTF8);
            Assert.Equal(3, tseLines.Length); // header + 2 rows
            Assert.Equal("1", tseLines[1].Split(';')[9]);
            Assert.Equal("2", tseLines[2].Split(';')[9]);

            // Verify ELSTER 146a XML
            var elster = _pack.GenerateObligation(GermanyComplianceRegistration.KassenSichVElsterObligationId, ctx);
            Assert.Equal(KassenSichVFormatter.ElsterFormat, elster.Format);
            Assert.Equal("ANMELDUNG", elster.Summary["actionType"]);
            Assert.Contains("<Hersteller>Epson</Hersteller>", elster.Content);
            Assert.Contains("<Modell>TM-T88VII-POS</Modell>", elster.Content);
            Assert.Contains("12/345/67890", elster.Content);
            Assert.Contains("A1B2C3D4E5F6", elster.Content);

            // Missing VAT table => refused
            var refused = _pack.ValidateObligation(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, ctx with { VatRateTable = null });
            Assert.False(refused.IsValid);
        }
        finally
        {
            try { Directory.Delete(tempState, recursive: true); } catch { }
        }
    }

    [Fact]
    public void KassenSichV_rejects_missing_brand_model_and_hotel_name_without_placeholders()
    {
        var cfg = DeKassenConfig();
        cfg.Compliance!.Germany!.KassenSichV!.CashRegisterBrand = null;
        cfg.Compliance!.Germany!.KassenSichV!.CashRegisterModel = "";

        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
            new DateTime(2027, 4, 10, 20, 0, 0, DateTimeKind.Utc), null, 20, 40, [], [],
            VatRateTable: DeVatTable());

        var validation = _pack.ValidateObligation(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, ctx);
        Assert.False(validation.IsValid);
        Assert.Contains(validation.MissingItems, m => m.FieldKey == "Compliance.Germany.KassenSichV.CashRegisterBrand");
        Assert.Contains(validation.MissingItems, m => m.FieldKey == "Compliance.Germany.KassenSichV.CashRegisterModel");
        Assert.Contains(validation.MissingItems, m => m.FieldKey == "Settings.HotelName");

        var elsterVal = _pack.ValidateObligation(GermanyComplianceRegistration.KassenSichVElsterObligationId, ctx);
        Assert.False(elsterVal.IsValid);
        Assert.Contains(elsterVal.MissingItems, m => m.FieldKey == "Compliance.Germany.KassenSichV.CashRegisterBrand");
        Assert.Contains(elsterVal.MissingItems, m => m.FieldKey == "Compliance.Germany.KassenSichV.CashRegisterModel");
        Assert.Contains(elsterVal.MissingItems, m => m.FieldKey == "Settings.HotelName");
    }

    [Fact]
    public void DryRunGermanyTseSimulator_persists_monotonic_counter_per_tse_across_restarts()
    {
        var tempState = Path.Combine(Path.GetTempPath(), "hd-tse-counter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempState);
        try
        {
            var sim1 = new DryRunGermanyTseSimulator(tempState);
            var reqA1 = new GermanyTseTransactionRequest("POS-1", "TSE-AAA", "1", DateTime.UtcNow, DateTime.UtcNow.AddSeconds(1), 50m, 3.27m, 7m, "Unbar");
            var reqA2 = new GermanyTseTransactionRequest("POS-1", "TSE-AAA", "2", DateTime.UtcNow, DateTime.UtcNow.AddSeconds(2), 75m, 4.91m, 7m, "Unbar");
            var reqB1 = new GermanyTseTransactionRequest("POS-2", "TSE-BBB", "1", DateTime.UtcNow, DateTime.UtcNow.AddSeconds(1), 100m, 6.54m, 7m, "Bar");

            var sA1 = sim1.SignTransaction(reqA1);
            var sA2 = sim1.SignTransaction(reqA2);
            var sB1 = sim1.SignTransaction(reqB1);

            Assert.Equal(1L, sA1.SignatureCounter);
            Assert.Equal(2L, sA2.SignatureCounter);
            Assert.Equal(1L, sB1.SignatureCounter);

            // Simulate process restart with a fresh simulator instance pointing at the same file-based directory
            var sim2 = new DryRunGermanyTseSimulator(tempState);
            var sA3 = sim2.SignTransaction(reqA1 with { TransactionNumber = "3" });
            var sB2 = sim2.SignTransaction(reqB1 with { TransactionNumber = "2" });

            Assert.Equal(3L, sA3.SignatureCounter);
            Assert.Equal(2L, sB2.SignatureCounter);
        }
        finally
        {
            try { Directory.Delete(tempState, recursive: true); } catch { }
        }
    }
}
