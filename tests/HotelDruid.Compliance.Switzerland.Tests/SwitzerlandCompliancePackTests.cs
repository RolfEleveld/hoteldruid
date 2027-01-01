using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Switzerland.Tests;

public sealed class SwitzerlandCompliancePackTests
{
    private static SystemConfiguration CreateChConfig() => new()
    {
        CountryCode = "CH",
        Compliance = new CountryComplianceSettingsDto
        {
            Switzerland = new SwitzerlandComplianceSettings
            {
                Enabled = true,
                Meldeschein = new SwitzerlandMeldescheinSettings
                {
                    Enabled = true,
                    CantonalChannel = "zh-kapo",
                    CantonCode = "ZH",
                    EstablishmentCode = "ZH-HOT-001",
                    AccommodationName = "Hotel Limmat"
                },
                Hesta = new SwitzerlandHestaSettings
                {
                    Enabled = true,
                    BurNumber = "99123456",
                    EstablishmentName = "Hotel Limmat",
                    CantonCode = "ZH",
                    AvailableRooms = 25,
                    AvailableBeds = 50
                },
                QrBill = new SwitzerlandQrBillSettings
                {
                    Enabled = true,
                    QrIban = "CH4431999123000889012",
                    CreditorName = "Hotel Limmat AG",
                    CreditorStreet = "Bahnhofstrasse",
                    CreditorBuildingNumber = "12",
                    CreditorPostalCode = "8001",
                    CreditorTown = "Zürich",
                    CreditorCountry = "CH",
                    Currency = "CHF"
                },
                Kurtaxe = new SwitzerlandKurtaxeSettings
                {
                    Enabled = true,
                    MunicipalityProfile = "zurich-citytax",
                    MunicipalityName = "Zürich",
                    CantonCode = "ZH",
                    EstablishmentCategory = "hotel",
                    Currency = "CHF"
                }
            }
        }
    };

    private static List<ComplianceStaySnapshot> SampleStays() =>
    [
        new(
            BookingId: "B-CH-1", Year: 2027, RoomId: "101",
            ArrivalDate: new DateOnly(2027, 4, 10), DepartureDate: new DateOnly(2027, 4, 13),
            Status: "confirmed", GuestCount: 2, CityTaxTotal: 0m, LeadClientId: "C-FR",
            Guests:
            [
                new("C-FR", "Dupont", "Jean", "M", new DateTime(1985, 3, 15), null, null, null,
                    "FR", "FR", null, "Lyon", "PASSPORT", "P998877", null, null, null, null, null, null,
                    new Dictionary<string, string>()),
                new("C-CH", "Meier", "Anna", "F", new DateTime(1990, 7, 22), null, null, null,
                    "CH", "CH", null, "Zürich", null, null, null, null, null, null, null, null,
                    new Dictionary<string, string> { [SwitzerlandComplianceFields.KeyKurtaxeExemption] = "LONG_STAY" })
            ])
    ];

    [Fact]
    public void Meldeschein_pluggable_channels_filter_foreign_vs_all_guests_in_ticino()
    {
        var pack = new SwitzerlandCompliancePack();
        var ctx = new ComplianceGenerationContext(
            CreateChConfig(), new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30),
            new DateTime(2027, 4, 10, 12, 0, 0, DateTimeKind.Utc), "Hotel Limmat", 25, 50, SampleStays(), []);

        var zhDoc = pack.GenerateObligation(SwitzerlandComplianceRegistration.MeldescheinObligationId, ctx);
        Assert.Equal("ch-zh-meldeschein-xml", zhDoc.Format);
        Assert.Equal(1, zhDoc.RecordCount);
        Assert.Contains("Dupont", zhDoc.Content);
        Assert.DoesNotContain("Meier", zhDoc.Content);

        var geDoc = pack.GenerateObligation(SwitzerlandComplianceRegistration.MeldescheinObligationId,
            ctx with { RegionalChannelOverride = "ge-police" });
        Assert.Equal("ch-ge-efiches-xml", geDoc.Format);
        Assert.Equal(1, geDoc.RecordCount);

        var tiDoc = pack.GenerateObligation(SwitzerlandComplianceRegistration.MeldescheinObligationId,
            ctx with { RegionalChannelOverride = "ti-polizia" });
        Assert.Equal("ch-ti-alloggiati-xml", tiDoc.Format);
        Assert.Equal(2, tiDoc.RecordCount);
        Assert.Contains("Meier", tiDoc.Content);
    }

    [Fact]
    public void Hesta_generates_monthly_xml_and_no_privacy_segments()
    {
        var pack = new SwitzerlandCompliancePack();
        var ctx = new ComplianceGenerationContext(
            CreateChConfig(), new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30),
            new DateTime(2027, 5, 2, 10, 0, 0, DateTimeKind.Utc), "Hotel Limmat", 25, 50, SampleStays(), []);

        var doc = pack.GenerateObligation(SwitzerlandComplianceRegistration.HestaObligationId, ctx);
        Assert.Equal(HestaFormatter.Format, doc.Format);
        Assert.Contains("<burNumber>99123456</burNumber>", doc.Content);
        Assert.Contains("countryCode=\"FR\"", doc.Content);
        Assert.Contains("countryCode=\"CH\"", doc.Content);
        Assert.Equal(6, doc.Summary["overnightStays"]);
        Assert.Null(pack.GetDocumentPrivacy(SwitzerlandComplianceRegistration.HestaObligationId, doc, ctx));
    }

    [Fact]
    public void QrBill_emits_spc_0200_with_structured_address_qrr_and_dated_vat()
    {
        var pack = new SwitzerlandCompliancePack();
        var vatTable = new ComplianceTaxRateTable
        {
            CountryCode = "CH",
            MunicipalityKey = "vat-ch",
            MunicipalityName = "Switzerland VAT",
            Currency = "CHF",
            Status = "verify",
            SourceUrl = "https://www.estv.admin.ch/",
            VerifiedOn = new DateOnly(2027, 1, 1),
            Periods =
            [
                new ComplianceTaxRatePeriod
                {
                    EffectiveFrom = new DateOnly(2018, 1, 1),
                    EffectiveTo = new DateOnly(2023, 12, 31),
                    Rates =
                    [
                        new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "Accommodation", RateType = "percentage", Amount = 3.7m },
                        new ComplianceTaxRateRule { CategoryCode = "standard", Label = "Standard", RateType = "percentage", Amount = 7.7m }
                    ]
                },
                new ComplianceTaxRatePeriod
                {
                    EffectiveFrom = new DateOnly(2024, 1, 1),
                    EffectiveTo = null,
                    Rates =
                    [
                        new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "Accommodation", RateType = "percentage", Amount = 3.8m },
                        new ComplianceTaxRateRule { CategoryCode = "standard", Label = "Standard", RateType = "percentage", Amount = 8.1m }
                    ]
                }
            ]
        };

        var inv2023 = new ComplianceInvoiceCityTaxSnapshot("I-2023", "20230001", new DateOnly(2023, 6, 15), "B-1", 250.00m, "CHF");
        var ctx2023 = new ComplianceGenerationContext(
            CreateChConfig(), new DateOnly(2023, 6, 1), new DateOnly(2023, 6, 30),
            new DateTime(2023, 6, 15, 10, 0, 0, DateTimeKind.Utc), "Hotel Limmat", 25, 50, [], [inv2023], TaxRateTable: vatTable);
        var doc2023 = pack.GenerateObligation(SwitzerlandComplianceRegistration.QrBillObligationId, ctx2023);
        Assert.Equal(3.7m, doc2023.Summary["accommodationVatPercent"]);
        Assert.Contains("3.7%", doc2023.Content);

        var inv2027 = new ComplianceInvoiceCityTaxSnapshot("I-2027", "20270001", new DateOnly(2027, 4, 13), "B-CH-1", 420.50m, "CHF");
        var ctx2027 = new ComplianceGenerationContext(
            CreateChConfig(), new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30),
            new DateTime(2027, 4, 13, 10, 0, 0, DateTimeKind.Utc), "Hotel Limmat", 25, 50, [], [inv2027], TaxRateTable: vatTable);
        var doc2027 = pack.GenerateObligation(SwitzerlandComplianceRegistration.QrBillObligationId, ctx2027);
        var lines = doc2027.Content.Split("\r\n");
        Assert.Equal(32, lines.Length);
        Assert.Equal("SPC", lines[0]);
        Assert.Equal("0200", lines[1]);
        Assert.Equal("CH4431999123000889012", lines[3]);
        Assert.Equal("S", lines[4]);
        Assert.Equal("420.50", lines[18]);
        Assert.Equal("CHF", lines[19]);
        Assert.Equal("QRR", lines[27]);
        Assert.Equal(27, lines[28].Length);
        Assert.Equal("EPD", lines[30]);
        Assert.Equal(3.8m, doc2027.Summary["accommodationVatPercent"]);
        Assert.Equal(8.1m, doc2027.Summary["standardVatPercent"]);
    }

    [Fact]
    public void Kurtaxe_uses_runtime_rate_table_and_retention_enforces_10y_or_958f()
    {
        var pack = new SwitzerlandCompliancePack();
        var zhTable = new ComplianceTaxRateTable
        {
            CountryCode = "CH",
            MunicipalityKey = "zurich-citytax",
            MunicipalityName = "Zürich City Tax",
            Currency = "CHF",
            Status = "verify",
            SourceUrl = "https://www.zuerioberland.ch/citytax/",
            VerifiedOn = new DateOnly(2027, 1, 1),
            Periods =
            [
                new ComplianceTaxRatePeriod
                {
                    EffectiveFrom = new DateOnly(2023, 1, 1),
                    Rates = [new ComplianceTaxRateRule { CategoryCode = "hotel", Label = "Hotel", RateType = "fixed", Amount = 3.50m }]
                }
            ]
        };

        var ctx = new ComplianceGenerationContext(
            CreateChConfig(), new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30),
            new DateTime(2027, 4, 30, 12, 0, 0, DateTimeKind.Utc), "Hotel Limmat", 25, 50, SampleStays(), [], TaxRateTable: zhTable);

        var doc = pack.GenerateObligation(SwitzerlandComplianceRegistration.KurtaxeObligationId, ctx);
        Assert.Equal(3, doc.Summary["taxablePersonNights"]);
        Assert.Equal(3, doc.Summary["exemptPersonNights"]);
        Assert.Equal(10.50m, doc.Summary["totalKurtaxe"]);

        var holds = pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.Invoice, "inv-1", ReferenceDate: new DateOnly(2027, 4, 13), Configuration: CreateChConfig()),
            new DateOnly(2027, 5, 1));
        Assert.Single(holds);
        Assert.Equal(10, holds[0].RetentionYears);
        Assert.Equal(new DateOnly(2037, 12, 31), holds[0].RetainUntil);
    }
}
