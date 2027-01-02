using System.Text.Json;
using System.Xml.Linq;
using HotelDruid.Compliance.Austria;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Austria.Tests;

public sealed class AustriaCompliancePackTests
{
    private readonly AustriaCompliancePack _pack = new();

    private static SystemConfiguration FullAtConfig() => new()
    {
        CountryCode = "AT",
        Compliance = new CountryComplianceSettingsDto
        {
            Austria = new AustriaComplianceSettings
            {
                Enabled = true,
                Gaesteverzeichnis = new AustriaGaesteverzeichnisSettings { Enabled = true, MunicipalityCode = "90001", AccommodationName = "Hotel Ringstrasse" },
                Beherbergungsstatistik = new AustriaBeherbergungsstatistikSettings { Enabled = true, MunicipalityCode = "90001", EstablishmentCode = "AT-W-001", AvailableRooms = 30, AvailableBeds = 60 },
                EInvoice = new AustriaEInvoiceSettings { Enabled = true, UidNumber = "ATU12345678", Profile = "ebinterface-6.1", DefaultOrderReference = "BUND-2027-01" },
                Rksv = new AustriaRksvSettings { Enabled = true, TaxNumber = "09 123/4567", CashRegisterId = "KASSE-W-01", CertificateSerialNumber = "1A2B3C4D" },
                Ortstaxe = new AustriaOrtstaxeSettings { Enabled = true, MunicipalityProfile = "vienna", MunicipalityName = "Wien" }
            }
        }
    };

    private static ComplianceTaxRateTable AtVatTable() => new()
    {
        CountryCode = "AT", MunicipalityKey = "at-vat", MunicipalityName = "Österreich — USt", Status = "verify", Currency = "EUR",
        Periods = [new ComplianceTaxRatePeriod { EffectiveFrom = new DateOnly(2018, 11, 1), Rates = [
            new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "10%", RateType = "percentage", Amount = 10m },
            new ComplianceTaxRateRule { CategoryCode = "standard", Label = "20%", RateType = "percentage", Amount = 20m }
        ]}]
    };

    private static ComplianceTaxRateTable ViennaOrtstaxeTable() => new()
    {
        CountryCode = "AT", MunicipalityKey = "vienna", MunicipalityName = "Wien — Ortstaxe", Status = "verify", Currency = "EUR",
        Periods = [
            new ComplianceTaxRatePeriod { EffectiveFrom = new DateOnly(2017, 1, 1), EffectiveTo = new DateOnly(2026, 6, 30), Rates = [new ComplianceTaxRateRule { CategoryCode = "standard", Label = "3.2%", RateType = "percentage", Amount = 3.2m }] },
            new ComplianceTaxRatePeriod { EffectiveFrom = new DateOnly(2026, 7, 1), Rates = [new ComplianceTaxRateRule { CategoryCode = "standard", Label = "5.0%", RateType = "percentage", Amount = 5.0m }] }
        ]
    };

    [Fact]
    public void Gaesteverzeichnis_handles_foreign_document_requirement_and_collective_reisegruppe()
    {
        var cfg = FullAtConfig();
        var atGuest = new ComplianceGuestSnapshot("g1", "Gruber", "Lukas", "M", new DateTime(1988, 5, 1), "Wien", null, "AT", "AT", "AT", null, "Wien", null, null, null, null, null, null, null, null,
            new Dictionary<string, string> { [AustriaComplianceFields.GroupLeaderFlag] = "true" });
        var deGuestNoDoc = new ComplianceGuestSnapshot("g2", "Schmidt", "Eva", "F", new DateTime(1992, 8, 12), "Berlin", null, "DE", "DE", "DE", null, "Berlin", null, null, null, null, null, null, null, null,
            new Dictionary<string, string>());
        var deGuestWithDoc = deGuestNoDoc with { DocumentType = "PASS", DocumentNumber = "C01X00T47", DocumentNation = "DE" };

        var stayMissing = new ComplianceStaySnapshot("b1", 2027, "101", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 12), "confirmed", 2, 0m, "g1", [atGuest, deGuestNoDoc]);
        var ctxMissing = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10), DateTime.UtcNow, "Hotel Ringstrasse", 30, 60, [stayMissing], []);
        var refused = _pack.ValidateObligation(AustriaComplianceRegistration.GaesteverzeichnisObligationId, ctxMissing);
        Assert.False(refused.IsValid);
        Assert.Contains(refused.MissingItems, m => m.FieldKey == "DocumentNumber" && m.EntityId == "g2");

        var stayOk = stayMissing with { Guests = [atGuest, deGuestWithDoc] };
        var doc = _pack.GenerateObligation(AustriaComplianceRegistration.GaesteverzeichnisObligationId, ctxMissing with { Stays = [stayOk] });
        Assert.Equal(2, doc.RecordCount);
        Assert.Equal(1, doc.Summary["collectiveGroupSheets"]);
        Assert.Contains("<Reisegruppe", doc.Content);
        Assert.Contains("C01X00T47", doc.Content);
    }

    [Fact]
    public void Beherbergungsstatistik_aggregates_arrivals_and_nights_by_origin()
    {
        var cfg = FullAtConfig();
        var g1 = new ComplianceGuestSnapshot("g1", "Gruber", "Lukas", "M", new DateTime(1988, 5, 1), null, null, "AT", "AT", "AT", null, "Wien", null, null, null, null, null, null, null, null, new Dictionary<string, string>());
        var g2 = new ComplianceGuestSnapshot("g2", "Schmidt", "Eva", "F", new DateTime(1992, 8, 12), null, null, "DE", "DE", "DE", null, "Berlin", "PASS", "P1", null, null, null, null, null, null, new Dictionary<string, string>());
        var stay = new ComplianceStaySnapshot("b1", 2027, "101", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 13), "confirmed", 2, 0m, "g1", [g1, g2]);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30), DateTime.UtcNow, "Hotel Ringstrasse", 30, 60, [stay], []);

        var doc = _pack.GenerateObligation(AustriaComplianceRegistration.BeherbergungsstatistikObligationId, ctx);
        Assert.Equal(2, doc.Summary["totalArrivals"]);
        Assert.Equal(6, doc.Summary["totalOvernightStays"]);
        var xml = XDocument.Parse(doc.Content);
        Assert.Equal("90001", xml.Root!.Attribute("gemeindekennzahl")?.Value);
    }

    [Fact]
    public void EInvoice_and_Rksv_use_runtime_vat_and_generate_ebinterface_and_dep_qr()
    {
        var cfg = FullAtConfig();
        var inv = new ComplianceInvoiceCityTaxSnapshot("d1", "AT-2027-001", new DateOnly(2027, 4, 10), "b1", 0m, "EUR", 200m, 20m, 220m);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10), DateTime.UtcNow, "Hotel Ringstrasse", 30, 60, [], [inv], VatRateTable: AtVatTable());

        var eb = _pack.GenerateObligation(AustriaComplianceRegistration.EInvoiceObligationId, ctx);
        Assert.Contains("ATU12345678", eb.Content);
        Assert.Contains("BUND-2027-01", eb.Content);
        Assert.Equal(10m, eb.Summary["vatRatePercent"]);

        var rksv = _pack.GenerateObligation(AustriaComplianceRegistration.RksvObligationId, ctx);
        Assert.Equal(true, rksv.Summary["providerSimulated"]);
        using var json = JsonDocument.Parse(rksv.Content);
        Assert.Contains("_R1-AT1_KASSE-W-01_AT-2027-001_", rksv.Content);
        Assert.Contains("FinanzOnlineRegistration", rksv.Content);
    }

    [Fact]
    public void Ortstaxe_resolves_dated_vienna_rate_transition_and_retention_rules()
    {
        var cfg = FullAtConfig();
        var stay = new ComplianceStaySnapshot("b1", 2027, "101", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 12), "confirmed", 2, 0m, "g1", []);
        var inv = new ComplianceInvoiceCityTaxSnapshot("d1", "AT-2027-001", new DateOnly(2027, 4, 12), "b1", 0m, "EUR", 200m, 20m, 220m);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30), DateTime.UtcNow, "Hotel Ringstrasse", 30, 60, [stay], [inv], TaxRateTable: ViennaOrtstaxeTable());

        var doc = _pack.GenerateObligation(AustriaComplianceRegistration.OrtstaxeObligationId, ctx);
        Assert.Equal(5.0m, doc.Summary["rateAmount"]); // post 1 Jul 2026 rate
        Assert.Equal(10.00m, doc.Summary["totalOrtstaxe"]); // 5% of 200 EUR

        var regHolds = _pack.EvaluateRetention(new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "r1", new DateOnly(2027, 4, 12), Configuration: cfg), new DateOnly(2027, 5, 1));
        Assert.Contains(regHolds, h => h.RetentionYears == 7 && h.RuleId == "compliance-at:meldeg-7y");
        var invHolds = _pack.EvaluateRetention(new PrivacyRetentionContext(PrivacyRecordCategory.Invoice, "i1", new DateOnly(2027, 4, 12), Configuration: cfg), new DateOnly(2027, 5, 1));
        Assert.Contains(invHolds, h => h.RetentionYears == 7 && h.RuleId == "compliance-at:bao-132-7y");
    }
}
