using System.Xml.Linq;
using HotelDruid.Compliance.Spain;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Spain.Tests;

public sealed class SpainDeferredTests
{
    private readonly SpainCompliancePack _pack = new();

    private static ComplianceTaxRateTable EsVatTable() => new()
    {
        CountryCode = "ES",
        MunicipalityKey = "es-vat",
        MunicipalityName = "España — IVA",
        Status = "verify",
        Currency = "EUR",
        Periods =
        [
            new ComplianceTaxRatePeriod
            {
                EffectiveFrom = new DateOnly(2012, 9, 1),
                Rates =
                [
                    new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "IVA 10%", RateType = "percentage", Amount = 10m }
                ]
            }
        ]
    };

    [Theory]
    [InlineData("araba", "https://ticketbai.araba.eus/tbai/qrtbai/", false)]
    [InlineData("bizkaia", "https://batuz.eus/QRTBAI/", true)]
    [InlineData("gipuzkoa", "https://tbai.egoitza.gipuzkoa.eus/qr/", false)]
    public void TicketBai_generates_chained_signed_xml_and_province_qr(string province, string expectedQrPrefix, bool expectBatuz)
    {
        var cfg = new SystemConfiguration
        {
            CountryCode = "ES",
            Compliance = new CountryComplianceSettingsDto
            {
                Spain = new SpainComplianceSettingsDto
                {
                    Enabled = true,
                    TicketBai = new SpainTicketBaiSettingsDto
                    {
                        Enabled = true,
                        Province = province,
                        IssuerNif = "B48123456",
                        IssuerName = "Hotel Bilbao SL",
                        LicenseTbai = "TBAI-LIC-0001",
                        DeveloperNif = "B20987654",
                        BatuzLroeEnabled = true
                    }
                }
            }
        };

        var inv1 = new ComplianceInvoiceCityTaxSnapshot("d1", "F2027-001", new DateOnly(2027, 5, 10), "b1", 0m, "EUR", 100m, 10m, 110m);
        var inv2 = new ComplianceInvoiceCityTaxSnapshot("d2", "F2027-002", new DateOnly(2027, 5, 10), "b2", 0m, "EUR", 200m, 20m, 220m);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 10),
            new DateTime(2027, 5, 10, 19, 0, 0, DateTimeKind.Utc), "Hotel Bilbao", 15, 30, [], [inv1, inv2],
            VatRateTable: EsVatTable());

        var doc = _pack.GenerateObligation(SpainComplianceRegistration.TicketBaiObligationId, ctx);
        Assert.Equal(TicketBaiFormatter.Format, doc.Format);
        Assert.Equal(expectBatuz, doc.Summary["batuzLroeEnabled"]);
        Assert.StartsWith(expectedQrPrefix, doc.Summary["sampleQrUrl"]?.ToString() ?? "", StringComparison.Ordinal);

        var xml = XDocument.Parse(doc.Content);
        Assert.Contains("EncadenamientoFacturaAnterior", doc.Content);
        Assert.Contains("TBAI-B48123456-100527-", doc.Content);
        Assert.Contains("XAdESPolicyIdentifier", doc.Content);
        Assert.Equal(2, doc.RecordCount);
    }

    [Fact]
    public void TicketBai_and_VeriFactu_are_mutually_exclusive()
    {
        var cfg = new SpainComplianceSettingsDto
        {
            Enabled = true,
            VeriFactu = new SpainVeriFactuSettingsDto { Enabled = true, IssuerNif = "B12345678", IssuerName = "Hotel" },
            TicketBai = new SpainTicketBaiSettingsDto
            {
                Enabled = true,
                Province = "bizkaia",
                IssuerNif = "B48123456",
                IssuerName = "Hotel",
                LicenseTbai = "LIC-1",
                DeveloperNif = "B20987654"
            }
        };

        var err = SpainComplianceRegistration.ValidateSettings("ES", cfg);
        Assert.NotNull(err);
        Assert.Contains("mutually exclusive", err!, StringComparison.OrdinalIgnoreCase);
    }
}
