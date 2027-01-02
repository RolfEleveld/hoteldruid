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
    public void KassenSichV_generates_dsfinvk_23_with_simulated_tse_qr_receipts_and_elster_146a_xml()
    {
        var cfg = DeKassenConfig();
        var inv = new ComplianceInvoiceCityTaxSnapshot("doc-de-1", "RE-2027-001", new DateOnly(2027, 4, 10), "b1", 0m, "EUR",
            NetTotal: 100m, TaxTotal: 7m, GrossTotal: 107m);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
            new DateTime(2027, 4, 10, 20, 0, 0, DateTimeKind.Utc), "Hotel Spree", 20, 40, [], [inv],
            VatRateTable: DeVatTable());

        var dsfinvk = _pack.GenerateObligation(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, ctx);
        Assert.Equal(KassenSichVFormatter.DsfinvkFormat, dsfinvk.Format);
        Assert.Equal(true, dsfinvk.Summary["providerSimulated"]);
        Assert.Equal(7m, dsfinvk.Summary["vatRatePercent"]);
        var xDoc = XDocument.Parse(dsfinvk.Content);
        Assert.Equal("2.3", xDoc.Root!.Attribute("version")?.Value);
        Assert.Contains("cashregister.csv", dsfinvk.Content);
        Assert.Contains("transactions_tse.csv", dsfinvk.Content);
        Assert.Contains("Kassenbeleg-V1", dsfinvk.Content);

        var elster = _pack.GenerateObligation(GermanyComplianceRegistration.KassenSichVElsterObligationId, ctx);
        Assert.Equal(KassenSichVFormatter.ElsterFormat, elster.Format);
        Assert.Equal("ANMELDUNG", elster.Summary["actionType"]);
        Assert.Contains("12/345/67890", elster.Content);
        Assert.Contains("A1B2C3D4E5F6", elster.Content);

        // Missing VAT table => refused
        var refused = _pack.ValidateObligation(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, ctx with { VatRateTable = null });
        Assert.False(refused.IsValid);
    }
}
