using System.Text.Json;
using HotelDruid.Compliance.UnitedKingdom;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.UnitedKingdom.Tests;

public sealed class UkCompliancePackTests
{
    private readonly UkCompliancePack _pack = new();

    private static SystemConfiguration FullUkConfig() => new()
    {
        CountryCode = "GB",
        Compliance = new CountryComplianceSettingsDto
        {
            UnitedKingdom = new UkComplianceSettings
            {
                Enabled = true,
                HotelRecords1972 = new UkHotelRecords1972Settings { Enabled = true, PremisesName = "The Royal Mile Hotel" },
                MtdVat = new UkMtdVatSettings { Enabled = true, VatRegistrationNumber = "GB123456789", ReportingPeriod = "quarterly" },
                VisitorLevy = new UkVisitorLevySettings { Enabled = true, LocalAuthorityProfile = "edinburgh-visitor-levy", LocalAuthorityName = "City of Edinburgh Council" },
                OccupancySurvey = new UkOccupancySurveySettings { Enabled = true, EstablishmentReference = "VE-001", AvailableRooms = 20, AvailableBeds = 40 }
            }
        }
    };

    private static ComplianceTaxRateTable GbVatTable() => new()
    {
        CountryCode = "GB", MunicipalityKey = "gb-vat", MunicipalityName = "UK VAT", Status = "verify", Currency = "GBP",
        Periods = [new ComplianceTaxRatePeriod { EffectiveFrom = new DateOnly(2011, 1, 4), Rates = [
            new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "20%", RateType = "percentage", Amount = 20m }
        ]}]
    };

    private static ComplianceTaxRateTable EdinburghLevyTable() => new()
    {
        CountryCode = "GB", MunicipalityKey = "edinburgh-visitor-levy", MunicipalityName = "Edinburgh", Status = "verify", Currency = "GBP",
        Periods = [new ComplianceTaxRatePeriod { EffectiveFrom = new DateOnly(2026, 7, 24), Rates = [
            new ComplianceTaxRateRule { CategoryCode = "standard", Label = "5% max 5 nights", RateType = "percentage", Amount = 5m, MaxTaxableNights = 5 }
        ]}]
    };

    [Fact]
    public void HotelRecords1972_exempts_under16_and_requires_passport_and_next_destination_for_non_irish_foreign_guests()
    {
        var cfg = FullUkConfig();
        var child = new ComplianceGuestSnapshot("g-child", "Smith", "Tom", "M", new DateTime(2015, 1, 1), null, null, "FR", "FR", "FR", null, "Paris", null, null, null, null, null, null, null, null, new Dictionary<string, string>());
        var irishAdult = new ComplianceGuestSnapshot("g-ie", "Murphy", "Siobhan", "F", new DateTime(1990, 5, 1), null, null, "IE", "IE", "IE", null, "Dublin", null, null, null, null, null, null, null, null, new Dictionary<string, string>());
        var frenchMissing = new ComplianceGuestSnapshot("g-fr", "Dupont", "Jean", "M", new DateTime(1985, 3, 1), null, null, "FR", "FR", "FR", null, "Lyon", null, null, null, null, null, null, null, null, new Dictionary<string, string>());
        var frenchComplete = frenchMissing with
        {
            DocumentType = "PASSPORT",
            DocumentNumber = "20AA12345",
            DocumentCity = "Lyon",
            ComplianceFields = new Dictionary<string, string> { [UkComplianceFields.NextDestination] = "Glasgow" }
        };

        var stayBad = new ComplianceStaySnapshot("b1", 2027, "101", new DateOnly(2027, 8, 10), new DateOnly(2027, 8, 12), "confirmed", 3, 0m, "g-fr", [child, irishAdult, frenchMissing]);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 8, 10), new DateOnly(2027, 8, 10), DateTime.UtcNow, "The Royal Mile Hotel", 20, 40, [stayBad], []);

        var refused = _pack.ValidateObligation(UkComplianceRegistration.HotelRecordsObligationId, ctx);
        Assert.False(refused.IsValid);
        Assert.Contains(refused.MissingItems, m => m.FieldKey == "DocumentNumber" && m.EntityId == "g-fr");
        Assert.Contains(refused.MissingItems, m => m.FieldKey == UkComplianceFields.NextDestination && m.EntityId == "g-fr");
        Assert.DoesNotContain(refused.MissingItems, m => m.EntityId == "g-child");
        Assert.DoesNotContain(refused.MissingItems, m => m.EntityId == "g-ie");

        var doc = _pack.GenerateObligation(UkComplianceRegistration.HotelRecordsObligationId,
            ctx with { Stays = [stayBad with { Guests = [child, irishAdult, frenchComplete] }] });
        Assert.Equal(2, doc.RecordCount); // child under 16 excluded; Irish + French adults recorded
        Assert.Equal(1, doc.Summary["nonBritishOrIrishGuests"]);
        Assert.Contains("20AA12345", doc.Content);
        Assert.Contains("Glasgow", doc.Content);
    }

    [Fact]
    public void MtdVat_and_EdinburghVisitorLevy_and_VoluntaryOccupancySurvey_generate_expected_outputs()
    {
        var cfg = FullUkConfig();
        // 7-night stay in Edinburgh: levy is 5% capped at 5 consecutive nights!
        var stay = new ComplianceStaySnapshot("b1", 2027, "101", new DateOnly(2027, 8, 1), new DateOnly(2027, 8, 8), "confirmed", 2, 0m, "g1", []);
        var inv = new ComplianceInvoiceCityTaxSnapshot("d1", "UK-2027-001", new DateOnly(2027, 8, 8), "b1", 0m, "GBP", 700m, 140m, 840m);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 8, 1), new DateOnly(2027, 8, 31), DateTime.UtcNow, "The Royal Mile Hotel", 20, 40, [stay], [inv],
            TaxRateTable: EdinburghLevyTable(), VatRateTable: GbVatTable());

        var mtd = _pack.GenerateObligation(UkComplianceRegistration.MtdVatObligationId, ctx);
        Assert.Equal(140m, mtd.Summary["box1VatDueSales"]);
        Assert.Equal(700L, mtd.Summary["box6TotalValueSalesExVat"]);
        using var j = JsonDocument.Parse(mtd.Content);
        Assert.Equal("123456789", j.RootElement.GetProperty("vrn").GetString());

        var levy = _pack.GenerateObligation(UkComplianceRegistration.VisitorLevyObligationId, ctx);
        // 5 of 7 nights of 700 GBP = 500 GBP * 5% = 25.00 GBP
        Assert.Equal(25.00m, levy.Summary["totalLevy"]);
        Assert.Equal(5, levy.Summary["maxTaxableNights"]);

        var survey = _pack.GenerateObligation(UkComplianceRegistration.OccupancySurveyObligationId, ctx);
        Assert.Equal(false, survey.Summary["mandatory"]);
        Assert.Equal(7, survey.Summary["occupiedRoomNights"]);

        var holds = _pack.EvaluateRetention(new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "r1", new DateOnly(2027, 8, 1), Configuration: cfg), new DateOnly(2028, 7, 1));
        Assert.Contains(holds, h => h.RuleId == "compliance-gb:hotel-records-12m" && h.RetainUntil == new DateOnly(2028, 8, 1));
    }
}
