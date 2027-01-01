using System.Text.Json;
using System.Xml.Linq;
using HotelDruid.Compliance.Italy;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy.Tests;

public sealed class ItalyCompliancePackTests
{
    private readonly ItalyCompliancePack _pack = new();

    private static SystemConfiguration EnabledItalyConfig(
        bool alloggiati = true,
        bool istat = true,
        bool cityTax = true,
        bool fatturaPa = true) => new()
    {
        CountryCode = "IT",
        DefaultCurrency = "EUR",
        FatturaPa = fatturaPa
            ? new FatturaPaSettingsDto(Enabled: true, PartitaIva: "IT01234567897", SdiRegistrationId: "ABC1234")
            : new FatturaPaSettingsDto(Enabled: false),
        Compliance = new CountryComplianceSettingsDto
        {
            Italy = new ItalyComplianceSettingsDto
            {
                Enabled = true,
                AlloggiatiWeb = new AlloggiatiWebSettingsDto
                {
                    Enabled = alloggiati,
                    StructureCode = "MI-00123",
                    Username = "MI001234",
                    QuesturaProvince = "MI",
                    DryRunOnly = true
                },
                Istat = new IstatStatisticsSettingsDto
                {
                    Enabled = istat,
                    RegionalChannel = "ross1000",
                    StructureCode = "015146-ALB-00123",
                    MunicipalityIstatCode = "015146",
                    TotalRooms = 12,
                    TotalBeds = 24
                },
                CityTax = new ItalyCityTaxSettingsDto
                {
                    Enabled = cityTax,
                    MunicipalityName = "Milano",
                    MunicipalityProvince = "MI",
                    CadastralCode = "F205",
                    ReportingPeriod = "quarterly",
                    TaxPayerFiscalCode = "01234567897",
                    ManagerLegalName = "Albergo Test S.r.l.",
                    ManagerEmail = "info@albergotest.it",
                    ManagerPhone = "0212345678",
                    Street = "Via Roma",
                    StreetNumber = "10",
                    PostalCode = "20121",
                    AtecoCode = "551000",
                    DeclarationType = "N",
                    PaymentReferences = "F24 2027-04-15 RIF 001",
                    GeneralNotes = "DICHIARAZIONE ANNUALE TEST",
                    StructureCategory = "Albergo 3 stelle"
                }
            }
        }
    };

    private static ComplianceGuestSnapshot CompleteItalianGuest(string id = "c1", string role = "16", string? exemption = null)
    {
        var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [ItalyComplianceFields.GuestRole] = role,
            [ItalyComplianceFields.BirthNationCode] = ItalyComplianceFields.ItalyStateCode,
            [ItalyComplianceFields.BirthPlaceCode] = "403015146",
            [ItalyComplianceFields.CitizenshipCode] = ItalyComplianceFields.ItalyStateCode,
            [ItalyComplianceFields.DocumentTypeCode] = "IDENT",
            [ItalyComplianceFields.DocumentIssuePlaceCode] = "403015146",
            [ItalyComplianceFields.ResidenceMunicipalityCode] = "403015146",
            [ItalyComplianceFields.TourismType] = "Culturale",
            [ItalyComplianceFields.Transport] = "Auto"
        };
        if (exemption is not null)
            bag[ItalyComplianceFields.CityTaxExemptionCode] = exemption;

        return new ComplianceGuestSnapshot(
            ClientId: id,
            LastName: "Rossi",
            FirstName: "Niccolò",
            Gender: "M",
            DateOfBirth: new DateTime(1985, 4, 12),
            BirthCity: "Milano",
            BirthRegion: "MI",
            BirthNation: "IT",
            Nationality: "IT",
            Nation: "IT",
            Region: "MI",
            City: "Milano",
            DocumentType: "ID",
            DocumentNumber: "CA12345AB",
            DocumentExpiry: new DateTime(2032, 4, 12),
            DocumentCity: "Milano",
            DocumentRegion: "MI",
            DocumentNation: "IT",
            TaxCode: "RSSNCL85D12F205Z",
            VatNumber: null,
            ComplianceFields: bag);
    }

    private static ComplianceGuestSnapshot CompleteForeignMemberGuest(string id = "c2", string? exemption = "MINORE")
    {
        var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [ItalyComplianceFields.GuestRole] = "19", // Family member -> no document required
            [ItalyComplianceFields.BirthNationCode] = "100000214", // Germany
            [ItalyComplianceFields.CitizenshipCode] = "100000214",
            [ItalyComplianceFields.ResidenceStateCode] = "100000214",
            [ItalyComplianceFields.TourismType] = "Culturale",
            [ItalyComplianceFields.Transport] = "Treno"
        };
        if (exemption is not null)
            bag[ItalyComplianceFields.CityTaxExemptionCode] = exemption;

        return new ComplianceGuestSnapshot(
            ClientId: id,
            LastName: "Müller",
            FirstName: "Éva",
            Gender: "F",
            DateOfBirth: new DateTime(2016, 7, 3),
            BirthCity: "München",
            BirthRegion: null,
            BirthNation: "DE",
            Nationality: "DE",
            Nation: "DE",
            Region: "BY",
            City: "München",
            DocumentType: null,
            DocumentNumber: null,
            DocumentExpiry: null,
            DocumentCity: null,
            DocumentRegion: null,
            DocumentNation: null,
            TaxCode: null,
            VatNumber: null,
            ComplianceFields: bag);
    }

    [Fact]
    public void Pack_is_inactive_by_default_and_obligations_toggle_independently()
    {
        var empty = new SystemConfiguration();
        Assert.False(_pack.IsPackEnabled(empty));
        Assert.Empty(_pack.GetActiveGuestFields(empty));
        Assert.Empty(_pack.GetMcpTools(empty));
        Assert.Empty(_pack.GetEventTypes(empty));

        // Wrong country refuses activation
        var wrongCountry = EnabledItalyConfig();
        wrongCountry.CountryCode = "DE";
        Assert.False(_pack.IsPackEnabled(wrongCountry));
        Assert.NotNull(_pack.ValidatePackConfiguration(wrongCountry));

        // Only Alloggiati enabled
        var partial = EnabledItalyConfig(alloggiati: true, istat: false, cityTax: false, fatturaPa: false);
        Assert.True(_pack.IsPackEnabled(partial));
        Assert.True(_pack.IsObligationEnabled(partial, ItalyComplianceRegistration.AlloggiatiObligationId));
        Assert.False(_pack.IsObligationEnabled(partial, ItalyComplianceRegistration.IstatObligationId));
        Assert.False(_pack.IsObligationEnabled(partial, ItalyComplianceRegistration.CityTaxPeriodicObligationId));
        Assert.False(_pack.IsObligationEnabled(partial, ItalyComplianceRegistration.FatturaPaObligationId));
        Assert.Contains(_pack.GetActiveGuestFields(partial), f => f.FieldKey == ItalyComplianceFields.GuestRole);
        Assert.DoesNotContain(_pack.GetActiveGuestFields(partial), f => f.FieldKey == ItalyComplianceFields.CityTaxExemptionCode);
    }

    [Fact]
    public void AlloggiatiWeb_generates_exact_168_char_golden_records_for_head_and_family_member()
    {
        var config = EnabledItalyConfig();
        var stay = new ComplianceStaySnapshot(
            BookingId: "b-100",
            Year: 2027,
            RoomId: "101",
            ArrivalDate: new DateOnly(2027, 3, 15),
            DepartureDate: new DateOnly(2027, 3, 18),
            Status: "checked-in",
            GuestCount: 2,
            CityTaxTotal: 15.00m,
            LeadClientId: "c1",
            Guests: [CompleteItalianGuest("c1", "17"), CompleteForeignMemberGuest("c2")]);

        var ctx = new ComplianceGenerationContext(
            Configuration: config,
            PeriodFrom: new DateOnly(2027, 3, 15),
            PeriodTo: new DateOnly(2027, 3, 15),
            UtcNow: new DateTime(2027, 3, 15, 18, 0, 0, DateTimeKind.Utc),
            HotelName: "Albergo Test",
            TotalRooms: 12,
            TotalBeds: 24,
            Stays: [stay],
            Invoices: []);

        var doc = _pack.GenerateObligation(ItalyComplianceRegistration.AlloggiatiObligationId, ctx);
        Assert.True(doc.DryRun);
        Assert.Equal("dry-run-generated", doc.Status);
        Assert.Equal("alloggiati-2027-03-15.txt", doc.FileName);
        Assert.Equal(2, doc.RecordCount);

        var lines = doc.Content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.Equal(AlloggiatiWebFormatter.RecordLength, line.Length));

        // Golden record 1: Italian family head (role 17), 3 nights, diacritic Niccolò -> NICCOLO, document present
        var expectedHead =
            "17" +
            "15/03/2027" +
            "03" +
            "ROSSI".PadRight(50) +
            "NICCOLO".PadRight(30) +
            "1" +
            "12/04/1985" +
            "403015146" +
            "MI" +
            "100000100" +
            "100000100" +
            "IDENT" +
            "CA12345AB".PadRight(20) +
            "403015146";
        Assert.Equal(168, expectedHead.Length);
        Assert.Equal(expectedHead, lines[0]);

        // Golden record 2: Foreign family member (role 19), Müller/Éva -> MULLER/EVA, blank Italian birth comune/province & blank doc fields
        var expectedMember =
            "19" +
            "15/03/2027" +
            "03" +
            "MULLER".PadRight(50) +
            "EVA".PadRight(30) +
            "2" +
            "03/07/2016" +
            new string(' ', 9) +
            new string(' ', 2) +
            "100000214" +
            "100000214" +
            new string(' ', 5) +
            new string(' ', 20) +
            new string(' ', 9);
        Assert.Equal(168, expectedMember.Length);
        Assert.Equal(expectedMember, lines[1]);
    }

    [Fact]
    public void AlloggiatiWeb_refuses_export_when_required_fields_are_missing_with_no_placeholders()
    {
        var config = EnabledItalyConfig();
        var incompleteGuest = new ComplianceGuestSnapshot(
            ClientId: "c-bad",
            LastName: "Bianchi",
            FirstName: "", // missing
            Gender: null,  // missing
            DateOfBirth: null, // missing
            BirthCity: null,
            BirthRegion: null,
            BirthNation: null,
            Nationality: null,
            Nation: null,
            Region: null,
            City: null,
            DocumentType: null,
            DocumentNumber: null,
            DocumentExpiry: null,
            DocumentCity: null,
            DocumentRegion: null,
            DocumentNation: null,
            TaxCode: null,
            VatNumber: null,
            ComplianceFields: new Dictionary<string, string>
            {
                [ItalyComplianceFields.GuestRole] = "16"
            });

        var stay = new ComplianceStaySnapshot(
            "b-bad", 2027, "102", new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 2),
            "confirmed", 1, 0m, "c-bad", [incompleteGuest]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 1),
            new DateTime(2027, 4, 1, 12, 0, 0, DateTimeKind.Utc), "Albergo Test", 10, 20, [stay], []);

        var ex = Assert.Throws<ComplianceValidationException>(() =>
            _pack.GenerateObligation(ItalyComplianceRegistration.AlloggiatiObligationId, ctx));

        Assert.False(ex.Validation.IsValid);
        var missingKeys = ex.Validation.MissingItems.Select(m => m.FieldKey).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("FirstName", missingKeys);
        Assert.Contains("Gender", missingKeys);
        Assert.Contains("DateOfBirth", missingKeys);
        Assert.Contains(ItalyComplianceFields.BirthNationCode, missingKeys);
        Assert.Contains(ItalyComplianceFields.CitizenshipCode, missingKeys);
        Assert.Contains(ItalyComplianceFields.DocumentTypeCode, missingKeys);
        Assert.Contains("DocumentNumber", missingKeys);
        Assert.Contains(ItalyComplianceFields.DocumentIssuePlaceCode, missingKeys);
    }

    [Fact]
    public void Istat_Ross1000_generates_valid_xml_with_arrivals_departures_and_origin_breakdown()
    {
        var config = EnabledItalyConfig();
        var stay = new ComplianceStaySnapshot(
            "b-200", 2027, "201", new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 3),
            "checked-out", 2, 10m, "c1", [CompleteItalianGuest("c1", "17"), CompleteForeignMemberGuest("c2")]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 3),
            new DateTime(2027, 6, 1, 9, 0, 0, DateTimeKind.Utc), "Albergo Test", 12, 24, [stay], []);

        var doc = _pack.GenerateObligation(ItalyComplianceRegistration.IstatObligationId, ctx);
        Assert.Equal("ross1000-xml", doc.Format);
        Assert.Equal("istat-ross1000-2027-05.xml", doc.FileName);
        Assert.Equal(2, doc.RecordCount);

        var xdoc = XDocument.Parse(doc.Content);
        Assert.Equal("movimenti", xdoc.Root!.Name.LocalName);
        Assert.Equal("015146-ALB-00123", xdoc.Root.Element("codice")!.Value);
        Assert.Equal("HotelDruid", xdoc.Root.Element("prodotto")!.Value);

        var movimenti = xdoc.Root.Elements("movimento").ToList();
        Assert.Equal(3, movimenti.Count);
        // Day 1 (20270501): 2 arrivals, 1 occupied room
        Assert.Equal("20270501", movimenti[0].Element("data")!.Value);
        Assert.Equal("1", movimenti[0].Element("struttura")!.Element("camereoccupate")!.Value);
        Assert.Equal(2, movimenti[0].Element("arrivi")!.Elements("arrivo").Count());
        // Day 3 (20270503): 2 departures
        Assert.Equal("20270503", movimenti[2].Element("data")!.Value);
        Assert.Equal(2, movimenti[2].Element("partenze")!.Elements("partenza").Count());

        var arrivals = movimenti[0].Element("arrivi")!.Elements("arrivo").ToList();
        var expectedDomestic = XElement.Parse(
            "<arrivo><idswh>b-200-c1</idswh><tipoalloggiato>17</tipoalloggiato><idcapo></idcapo>" +
            "<sesso>M</sesso><cittadinanza>100000100</cittadinanza><statoresidenza>100000100</statoresidenza>" +
            "<luogoresidenza>403015146</luogoresidenza><datanascita>19850412</datanascita>" +
            "<statonascita>100000100</statonascita><comunenascita>403015146</comunenascita>" +
            "<tipoturismo>Culturale</tipoturismo><mezzotrasporto>Auto</mezzotrasporto><esenzioneimposta></esenzioneimposta></arrivo>");
        Assert.True(XNode.DeepEquals(expectedDomestic, arrivals[0]), arrivals[0].ToString());
        Assert.Equal("b-200-c1", arrivals[1].Element("idcapo")!.Value);
        Assert.Equal("100000214", arrivals[1].Element("statoresidenza")!.Value);
        Assert.Equal("München", arrivals[1].Element("luogoresidenza")!.Value);
        var departure = movimenti[2].Element("partenze")!.Elements("partenza").Last();
        Assert.Equal("b-200-c2", departure.Element("idswh")!.Value);
        Assert.Equal("19", departure.Element("tipoalloggiato")!.Value);

        var longStay = stay with { BookingId = "booking-with-a-very-long-identifier" };
        var longDoc = _pack.GenerateObligation(ItalyComplianceRegistration.IstatObligationId, ctx with { Stays = [longStay] });
        Assert.All(XDocument.Parse(longDoc.Content).Descendants("idswh"), e => Assert.InRange(e.Value.Length, 1, 20));

        var incomplete = CompleteForeignMemberGuest("c2");
        ((Dictionary<string, string>)incomplete.ComplianceFields).Remove(ItalyComplianceFields.GuestRole);
        var refused = _pack.ValidateObligation(ItalyComplianceRegistration.IstatObligationId,
            ctx with { Stays = [stay with { Guests = [CompleteItalianGuest("c1", "17"), incomplete] }] });
        Assert.False(refused.IsValid);
        Assert.Contains(refused.MissingItems, m => m.FieldKey == ItalyComplianceFields.GuestRole && m.EntityId == "c2");

        Assert.Equal(2, doc.Summary["totalArrivals"]);
        Assert.Equal(4, doc.Summary["totalOvernightStays"]); // 2 guests * 2 nights
    }

    [Fact]
    public void CityTax_generates_periodic_csv_and_annual_mef_fixed_1900_golden_file_with_exemptions()
    {
        var config = EnabledItalyConfig();
        var stay = new ComplianceStaySnapshot(
            "b-300", 2027, "301", new DateOnly(2027, 2, 10), new DateOnly(2027, 2, 13),
            "checked-out", 2, 15.00m, "c1", [CompleteItalianGuest("c1", "17"), CompleteForeignMemberGuest("c2", "MINORE")]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 1, 1), new DateOnly(2027, 3, 31),
            new DateTime(2027, 4, 10, 9, 0, 0, DateTimeKind.Utc), "Albergo Test", 12, 24, [stay], []);

        var periodic = _pack.GenerateObligation(ItalyComplianceRegistration.CityTaxPeriodicObligationId, ctx);
        Assert.Equal("italy-city-tax-periodic-csv", periodic.Format);
        Assert.Contains("b-300,2027-02-10,2027-02-13,3,2,3,3,MINORE,15.00,EUR", periodic.Content);

        var annualCtx = ctx with
        {
            PeriodFrom = new DateOnly(2027, 1, 1),
            PeriodTo = new DateOnly(2027, 12, 31),
            UtcNow = new DateTime(2028, 5, 10, 9, 0, 0, DateTimeKind.Utc)
        };
        var annual = _pack.GenerateObligation(ItalyComplianceRegistration.CityTaxAnnualObligationId, annualCtx);
        Assert.Equal("italy-mef-city-tax-annual-fixed-1900", annual.Format);
        Assert.Equal("mef-imposta-soggiorno-2027.txt", annual.FileName);
        Assert.Equal("text/plain; charset=iso-8859-1", annual.ContentType);
        Assert.Equal(6, annual.RecordCount);
        Assert.Equal(6 * ItalyCityTaxFormatter.MefRecordLength, annual.Content.Length);

        static string Slice(string rec, int pos1Based, int len) => rec.Substring(pos1Based - 1, len);

        var records = Enumerable.Range(0, 6)
            .Select(i => annual.Content.Substring(i * 1900, 1900))
            .ToList();

        Assert.All(records, r =>
        {
            Assert.Equal(1900, r.Length);
            Assert.Equal("A\r\n", Slice(r, 1898, 3));
        });

        // Golden Record A (Header)
        Assert.Equal("A", Slice(records[0], 1, 1));
        Assert.Equal("SOG00", Slice(records[0], 16, 5));
        Assert.Equal("01", Slice(records[0], 21, 2));
        Assert.Equal("01234567897     ", Slice(records[0], 23, 16));
        Assert.Equal("00010001", Slice(records[0], 522, 8));

        // Golden Record B (Frontespizio)
        Assert.Equal("B", Slice(records[1], 1, 1));
        Assert.Equal("01234567897     ", Slice(records[1], 2, 16));
        Assert.Equal("00000001", Slice(records[1], 18, 8));
        Assert.Equal("20282027N", Slice(records[1], 90, 9));
        Assert.Equal("MILANO", Slice(records[1], 99, 50).TrimEnd());
        Assert.Equal("MI", Slice(records[1], 149, 2));
        Assert.Equal("F205", Slice(records[1], 151, 4));
        Assert.Equal("100010", Slice(records[1], 155, 6)); // Gestore=1, Impresa Si=1
        Assert.Equal("01234567897", Slice(records[1], 161, 11));
        Assert.Equal("01234567897     ", Slice(records[1], 172, 16));
        Assert.Equal("INFO@ALBERGOTEST.IT", Slice(records[1], 188, 100).TrimEnd());
        Assert.Equal("0212345678", Slice(records[1], 288, 20).TrimEnd());
        Assert.Equal("ALBERGO TEST S.R.L.", Slice(records[1], 994, 100).TrimEnd());
        Assert.Equal("1", Slice(records[1], 1094, 1)); // Domicilio in Italia
        Assert.Equal("VIA ROMA", Slice(records[1], 1095, 100).TrimEnd());
        Assert.Equal("10", Slice(records[1], 1195, 15).TrimEnd());
        Assert.Equal("20121", Slice(records[1], 1210, 5));
        Assert.Equal("MILANO", Slice(records[1], 1215, 50).TrimEnd());
        Assert.Equal("MI", Slice(records[1], 1265, 2));
        Assert.Equal("1", Slice(records[1], 1709, 1)); // Firma

        // Golden Record C (Struttura ricettiva + Q1..Q4)
        Assert.Equal("C", Slice(records[2], 1, 1));
        Assert.Equal("00001", Slice(records[2], 90, 5));
        Assert.Equal("ALBERGO TEST", Slice(records[2], 95, 200).TrimEnd());
        Assert.Equal("10", Slice(records[2], 295, 2)); // Commerciale Si=1, No=0
        Assert.Equal("551000  ", Slice(records[2], 297, 8));
        Assert.Equal("01234567897     ", Slice(records[2], 305, 16));
        Assert.Equal("01234567897", Slice(records[2], 321, 11));
        // Q1: 15.00 EUR / 3 taxable nights = 5,00 EUR; 3 ordinary nights; 3 exempt nights
        Assert.Equal("5,00", Slice(records[2], 819, 17).TrimEnd());
        Assert.Equal("3", Slice(records[2], 853, 20).TrimEnd());
        Assert.Equal("00000000000000003", Slice(records[2], 873, 17));
        // Q2: 0 nights
        Assert.Equal("0,00", Slice(records[2], 910, 17).TrimEnd());
        Assert.Equal("0", Slice(records[2], 944, 20).TrimEnd());
        Assert.Equal("00000000000000000", Slice(records[2], 964, 17));

        // Golden Record D (Versamenti: 1-char progressivo + 15-digit rounded euro)
        Assert.Equal("D", Slice(records[3], 1, 1));
        Assert.Equal("1", Slice(records[3], 18, 1));
        Assert.Equal("F24 2027-04-15 RIF 001", Slice(records[3], 83, 1800).TrimEnd());
        Assert.Equal("000000000000015", Slice(records[3], 1883, 15));

        // Golden Record E (Annotazioni)
        Assert.Equal("E", Slice(records[4], 1, 1));
        Assert.Equal("00000001", Slice(records[4], 18, 8));
        Assert.Equal("DICHIARAZIONE ANNUALE TEST", Slice(records[4], 90, 1808).TrimEnd());

        // Golden Record Z (Trailer)
        Assert.Equal("Z10000000011000000001", Slice(records[5], 1, 21));

        // Rounding per Art. 1 c. 166 L. 296/2006
        Assert.Equal(15L, ItalyCityTaxFormatter.RoundMefEuro(15.49m));
        Assert.Equal(16L, ItalyCityTaxFormatter.RoundMefEuro(15.50m));

        // Missing mandatory MEF fields must refuse generation ("empty is empty")
        var incompleteCfg = EnabledItalyConfig();
        incompleteCfg.Compliance!.Italy!.CityTax!.AtecoCode = null;
        incompleteCfg.Compliance.Italy.CityTax.ManagerEmail = null;
        var invalid = _pack.ValidateObligation(ItalyComplianceRegistration.CityTaxAnnualObligationId, annualCtx with { Configuration = incompleteCfg });
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.MissingItems, m => m.FieldKey == "Compliance.Italy.CityTax.AtecoCode");
        Assert.Contains(invalid.MissingItems, m => m.FieldKey == "Compliance.Italy.CityTax.ManagerEmail");
    }

    [Fact]
    public void Retention_rules_enforce_5y_alloggiati_5y_city_tax_and_10y_fatturapa_only_when_enabled()
    {
        var enabled = EnabledItalyConfig();
        var asOf = new DateOnly(2027, 1, 1);

        var regHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "reg-1", ReferenceDate: new DateOnly(2024, 6, 1), Configuration: enabled),
            asOf);
        Assert.Contains(regHolds, h => h.RuleId == "compliance-it:alloggiati-5y" && h.RetentionYears == 5);

        var cityTaxHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.Booking, "b-1", ReferenceDate: new DateOnly(2024, 6, 1), Configuration: enabled),
            asOf);
        Assert.Contains(cityTaxHolds, h => h.RuleId == "compliance-it:city-tax-5y" && h.RetentionYears == 5);

        var invoiceHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.Invoice, "inv-1", ReferenceDate: new DateOnly(2020, 6, 1), Configuration: enabled),
            asOf);
        Assert.Contains(invoiceHolds, h => h.RuleId == "compliance-it:fatturapa-10y" && h.RetentionYears == 10);

        // Disabled config yields zero holds
        var disabledHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "reg-2", ReferenceDate: new DateOnly(2026, 6, 1), Configuration: new SystemConfiguration()),
            asOf);
        Assert.Empty(disabledHolds);
    }
}
