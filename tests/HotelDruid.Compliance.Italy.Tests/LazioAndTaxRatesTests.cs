using HotelDruid.Compliance.Italy;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy.Tests;

public sealed class LazioAndTaxRatesTests
{
    private readonly ItalyCompliancePack _pack = new();

    private static ComplianceTaxRateTable RomaMultiPeriodTable() => new()
    {
        CountryCode = "IT",
        MunicipalityKey = "roma-capitale",
        MunicipalityName = "Roma Capitale",
        Region = "Lazio",
        Status = "verified",
        SourceUrl = "https://www.comune.roma.it/web-resources/cms/documents/Nuove_tariffe_contributo_di_soggiorno_dal_01.10.2023_logo.pdf",
        VerifiedOn = new DateOnly(2027, 1, 1),
        FilingFrequency = "quarterly",
        DeadlineRule = "Quarterly by 16th of following month via GECOS / PagoPA",
        PortalName = "Roma Capitale GECOS / PagoPA",
        Currency = "EUR",
        Periods =
        [
            new ComplianceTaxRatePeriod
            {
                EffectiveFrom = new DateOnly(2014, 9, 1),
                EffectiveTo = new DateOnly(2023, 9, 30),
                LegalReference = "Deliberazione AC Roma Capitale n. 44/2014",
                Rates =
                [
                    new ComplianceTaxRateRule { CategoryCode = "hotel-4", Label = "Albergo 4 stelle", Stars = 4, RateType = "fixed", Amount = 6.00m, MaxTaxableNights = 10 },
                    new ComplianceTaxRateRule { CategoryCode = "campeggio", Label = "Campeggio", RateType = "fixed", Amount = 2.00m, MaxTaxableNights = 5 }
                ]
            },
            new ComplianceTaxRatePeriod
            {
                EffectiveFrom = new DateOnly(2023, 10, 1),
                EffectiveTo = null,
                LegalReference = "Deliberazione GC Roma Capitale n. 255/2023",
                Rates =
                [
                    new ComplianceTaxRateRule { CategoryCode = "hotel-4", Label = "Albergo 4 stelle", Stars = 4, RateType = "fixed", Amount = 7.50m, MaxTaxableNights = 10 },
                    new ComplianceTaxRateRule { CategoryCode = "campeggio", Label = "Campeggio", RateType = "fixed", Amount = 3.00m, MaxTaxableNights = 5 }
                ],
                Exemptions =
                [
                    new ComplianceTaxExemptionRule { Code = "MINORE_10", Label = "Minori fino a 10 anni" },
                    new ComplianceTaxExemptionRule { Code = "AIRBNB", Label = "Escluso Airbnb" }
                ]
            }
        ]
    };

    [Fact]
    public void Lazio_ross1000_lazio_channel_and_Emilia_Romagna_alternative_both_generate_valid_ISTAT_xml()
    {
        var cfg = new SystemConfiguration
        {
            CountryCode = "IT",
            DefaultCurrency = "EUR",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Istat = new IstatStatisticsSettingsDto
                    {
                        Enabled = true,
                        RegionalChannel = Ross1000LazioChannel.Id,
                        StructureCode = "RM-VILLA-001",
                        MunicipalityIstatCode = "058091",
                        TotalRooms = 12,
                        TotalBeds = 24
                    }
                }
            }
        };

        var guest = new ComplianceGuestSnapshot(
            "c-1", "Rossi", "Elena", "F", new DateTime(1988, 4, 12),
            "Roma", "RM", "IT", "IT", "IT", "RM", "Roma",
            "ID", "CA12345AA", null, "Roma", "RM", "IT", null, null,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [ItalyComplianceFields.GuestRole] = "16",
                [ItalyComplianceFields.BirthNationCode] = ItalyComplianceFields.ItalyStateCode,
                [ItalyComplianceFields.BirthPlaceCode] = "412058091",
                [ItalyComplianceFields.CitizenshipCode] = ItalyComplianceFields.ItalyStateCode,
                [ItalyComplianceFields.DocumentTypeCode] = "IDENT",
                [ItalyComplianceFields.DocumentIssuePlaceCode] = "412058091",
                [ItalyComplianceFields.ResidenceStateCode] = ItalyComplianceFields.ItalyStateCode,
                [ItalyComplianceFields.ResidenceMunicipalityCode] = "412058091",
                [ItalyComplianceFields.TourismType] = "Culturale",
                [ItalyComplianceFields.Transport] = "Auto"
            });

        var stay = new ComplianceStaySnapshot(
            "b-rm-1", 2027, "101", new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 4),
            "checked-out", 1, 0m, "c-1", [guest]);

        var lazioCtx = new ComplianceGenerationContext(
            cfg, new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30),
            new DateTime(2027, 5, 5, 9, 0, 0, DateTimeKind.Utc), "Villa Annunziata", 12, 24, [stay], []);

        var lazioDoc = _pack.GenerateObligation(ItalyComplianceRegistration.IstatObligationId, lazioCtx);
        Assert.Equal("ross1000-lazio-xml", lazioDoc.Format);
        Assert.StartsWith("istat-ross1000-lazio-", lazioDoc.FileName);
        Assert.Equal("Lazio", lazioDoc.Summary["region"]);
        Assert.Equal("RADAR", lazioDoc.Summary["replacesLegacySystem"]);

        // Emilia-Romagna alternative channel still works via override
        var erDoc = _pack.GenerateObligation(ItalyComplianceRegistration.IstatObligationId,
            lazioCtx with { RegionalChannelOverride = "ross1000-er" });
        Assert.Equal("ross1000-xml", erDoc.Format);
    }

    [Fact]
    public void Date_effective_rate_lookup_and_Roma_Capitale_10_night_cap_preserve_historical_rates()
    {
        var table = RomaMultiPeriodTable();

        // Date-effective lookup
        var oldRate = ComplianceTaxRateResolver.Resolve(table, new DateOnly(2023, 9, 15), "hotel-4");
        Assert.NotNull(oldRate);
        Assert.Equal(6.00m, oldRate!.Amount);
        Assert.Equal(10, oldRate.MaxTaxableNights);

        var newRate = ComplianceTaxRateResolver.Resolve(table, new DateOnly(2026, 5, 10), "hotel-4");
        Assert.NotNull(newRate);
        Assert.Equal(7.50m, newRate!.Amount);
        Assert.Equal(10, newRate.MaxTaxableNights);

        var campRate = ComplianceTaxRateResolver.Resolve(table, new DateOnly(2026, 5, 10), "campeggio");
        Assert.Equal(3.00m, campRate!.Amount);
        Assert.Equal(5, campRate.MaxTaxableNights);

        // Historical stay (12 nights in Sep 2023 -> capped to 10 nights at old €6.00 = €60.00)
        var cfg = new SystemConfiguration
        {
            CountryCode = "IT",
            DefaultCurrency = "EUR",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    CityTax = new ItalyCityTaxSettingsDto
                    {
                        Enabled = true,
                        MunicipalityName = "Roma Capitale",
                        CadastralCode = "H501",
                        ReportingPeriod = "quarterly",
                        MunicipalityRateKey = "roma-capitale",
                        StructureCategoryCode = "hotel-4"
                    }
                }
            }
        };

        var g = new ComplianceGuestSnapshot(
            "c-1", "Bianchi", "Marco", "M", new DateTime(1985, 1, 1),
            null, null, null, "IT", "IT", "MI", "Milano", null, null, null, null, null, null, null, null, new Dictionary<string, string>());

        var oldStay = new ComplianceStaySnapshot(
            "b-old", 2023, "101", new DateOnly(2023, 9, 10), new DateOnly(2023, 9, 22),
            "checked-out", 1, 0m, "c-1", [g]);
        var oldCtx = new ComplianceGenerationContext(
            cfg, new DateOnly(2023, 7, 1), new DateOnly(2023, 9, 30),
            new DateTime(2023, 10, 10, 9, 0, 0, DateTimeKind.Utc), "Villa Annunziata", 12, 24, [oldStay], [],
            TaxRateTable: table);

        var oldDoc = _pack.GenerateObligation(ItalyComplianceRegistration.CityTaxPeriodicObligationId, oldCtx);
        Assert.Equal(10, oldDoc.Summary["totalTaxableNights"]);
        Assert.Equal(2, oldDoc.Summary["totalCappedNights"]);
        Assert.Equal(60.00m, oldDoc.Summary["totalCityTaxCollected"]);

        // New stay (12 nights in May 2026 -> capped to 10 nights at new €7.50 = €75.00)
        var newStay = new ComplianceStaySnapshot(
            "b-new", 2026, "101", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 13),
            "checked-out", 1, 0m, "c-1", [g]);
        var newCtx = new ComplianceGenerationContext(
            cfg, new DateOnly(2026, 4, 1), new DateOnly(2026, 6, 30),
            new DateTime(2026, 7, 10, 9, 0, 0, DateTimeKind.Utc), "Villa Annunziata", 12, 24, [newStay], [],
            TaxRateTable: table);

        var newDoc = _pack.GenerateObligation(ItalyComplianceRegistration.CityTaxPeriodicObligationId, newCtx);
        Assert.Equal(10, newDoc.Summary["totalTaxableNights"]);
        Assert.Equal(2, newDoc.Summary["totalCappedNights"]);
        Assert.Equal(75.00m, newDoc.Summary["totalCityTaxCollected"]);
    }
}
