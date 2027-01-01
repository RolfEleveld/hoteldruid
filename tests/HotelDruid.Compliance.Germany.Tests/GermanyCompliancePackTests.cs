using System.Xml.Linq;
using HotelDruid.Compliance.Germany;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Germany.Tests;

public sealed class GermanyCompliancePackTests
{
    private readonly GermanyCompliancePack _pack = new();

    private static SystemConfiguration EnabledGermanyConfig(
        bool meldeschein = true,
        bool beherb = true,
        bool einvoice = true,
        bool cityTax = true,
        int totalBeds = 40,
        int totalRooms = 28) => new()
    {
        CountryCode = "DE",
        DefaultCurrency = "EUR",
        BusinessEInvoice = einvoice,
        Compliance = new CountryComplianceSettingsDto
        {
            Germany = new GermanyComplianceSettingsDto
            {
                Enabled = true,
                Meldeschein = new GermanyMeldescheinSettingsDto
                {
                    Enabled = meldeschein,
                    AccommodationName = "Hotel Lindenhof Berlin",
                    ElectronicProcedureEnabled = true,
                    LocalAuthorityName = "Bezirksamt Mitte von Berlin"
                },
                Beherbergungsstatistik = new GermanyBeherbergungsstatistikSettingsDto
                {
                    Enabled = beherb,
                    Channel = "estatistik-core",
                    ReportingNumber = "BE-0045412",
                    StateCode = "BE",
                    TotalBeds = totalBeds,
                    TotalRooms = totalRooms
                },
                EInvoice = new GermanyEInvoiceSettingsDto
                {
                    Enabled = einvoice,
                    VatId = "DE123456789",
                    Profile = "xrechnung-cii"
                },
                CityTax = new GermanyCityTaxSettingsDto
                {
                    Enabled = cityTax,
                    MunicipalityProfile = "berlin",
                    MunicipalityName = "Berlin",
                    TaxNumber = "29/123/45678",
                    ReportingPeriod = "quarterly",
                    TaxRatePercent = 7.5m
                }
            }
        }
    };

    private static ComplianceGuestSnapshot ForeignGuest(string id = "c-fr", string mode = "electronic-sca", string? exemption = null)
    {
        var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GermanyComplianceFields.ResidenceAddress] = "Rue de Rivoli 12, 75001",
            [GermanyComplianceFields.MeldescheinMode] = mode,
            [GermanyComplianceFields.AccompanyingForeignCount] = "1"
        };
        if (mode == "electronic-sca")
            bag[GermanyComplianceFields.PaymentReference] = "SCA-TX-998877";
        if (exemption is not null)
            bag[GermanyComplianceFields.CityTaxExemptionCode] = exemption;

        return new ComplianceGuestSnapshot(
            ClientId: id,
            LastName: "Dupont",
            FirstName: "Camille",
            Gender: "F",
            DateOfBirth: new DateTime(1990, 6, 15),
            BirthCity: "Paris", BirthRegion: null, BirthNation: "FR",
            Nationality: "FR", Nation: "FR", Region: "IDF", City: "Paris",
            DocumentType: "PASSPORT", DocumentNumber: "20AB12345",
            DocumentExpiry: new DateTime(2031, 6, 15),
            DocumentCity: "Paris", DocumentRegion: null, DocumentNation: "FR",
            TaxCode: null, VatNumber: null, ComplianceFields: bag);
    }

    private static ComplianceGuestSnapshot GermanGuest(string id = "c-de", string? exemption = "BERUFLICH")
    {
        var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (exemption is not null)
            bag[GermanyComplianceFields.CityTaxExemptionCode] = exemption;

        return new ComplianceGuestSnapshot(
            ClientId: id,
            LastName: "Schmidt",
            FirstName: "Lukas",
            Gender: "M",
            DateOfBirth: new DateTime(1984, 3, 20),
            BirthCity: "Hamburg", BirthRegion: "HH", BirthNation: "DE",
            Nationality: "DE", Nation: "DE", Region: "HH", City: "Hamburg",
            DocumentType: null, DocumentNumber: null, DocumentExpiry: null,
            DocumentCity: null, DocumentRegion: null, DocumentNation: null,
            TaxCode: null, VatNumber: null, ComplianceFields: bag);
    }

    [Fact]
    public void Pack_is_inactive_by_default_and_obligations_toggle_independently()
    {
        var empty = new SystemConfiguration();
        Assert.False(_pack.IsPackEnabled(empty));
        Assert.Empty(_pack.GetActiveGuestFields(empty));
        Assert.Empty(_pack.GetMcpTools(empty));
        Assert.Empty(_pack.GetEventTypes(empty));

        var partial = EnabledGermanyConfig(meldeschein: true, beherb: false, einvoice: false, cityTax: false);
        Assert.True(_pack.IsPackEnabled(partial));
        Assert.True(_pack.IsObligationEnabled(partial, GermanyComplianceRegistration.MeldescheinObligationId));
        Assert.False(_pack.IsObligationEnabled(partial, GermanyComplianceRegistration.BeherbergungsstatistikObligationId));
        Assert.Contains(_pack.GetActiveGuestFields(partial), f => f.FieldKey == GermanyComplianceFields.ResidenceAddress);
        Assert.DoesNotContain(_pack.GetActiveGuestFields(partial), f => f.FieldKey == GermanyComplianceFields.CityTaxExemptionCode);
    }

    [Fact]
    public void Meldeschein_generates_golden_xml_for_foreign_guest_and_exempts_German_national_per_BEG_IV()
    {
        var config = EnabledGermanyConfig();
        var stay = new ComplianceStaySnapshot(
            "b-de-1", 2027, "101", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 13),
            "checked-in", 2, 18.75m, "c-fr", [ForeignGuest("c-fr"), GermanGuest("c-de")]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
            new DateTime(2027, 4, 10, 15, 0, 0, DateTimeKind.Utc), "Hotel Lindenhof Berlin", 28, 40, [stay], []);

        var doc = _pack.GenerateObligation(GermanyComplianceRegistration.MeldescheinObligationId, ctx);
        Assert.Equal("de-bmg-meldeschein-xml", doc.Format);
        Assert.Equal("meldeschein-2027-04-10.xml", doc.FileName);
        Assert.Equal(1, doc.RecordCount);
        Assert.Equal(1, doc.Summary["exemptedGermanNationals"]);

        var xdoc = XDocument.Parse(doc.Content);
        var record = Assert.Single(xdoc.Root!.Element("meldescheine")!.Elements("meldeschein"));
        var expected = XElement.Parse(
            "<meldeschein bookingId=\"b-de-1\" clientId=\"c-fr\">" +
            "<verfahren>electronic-sca</verfahren><ankunft>2027-04-10</ankunft><abreise>2027-04-13</abreise>" +
            "<familienname>Dupont</familienname><vorname>Camille</vorname><geburtsdatum>1990-06-15</geburtsdatum>" +
            "<staatsangehoerigkeit>FR</staatsangehoerigkeit>" +
            "<anschrift><strassePlz>Rue de Rivoli 12, 75001</strassePlz><ort>Paris</ort><land>FR</land></anschrift>" +
            "<passnummer>20AB12345</passnummer><mitreisendeFamilie>1</mitreisendeFamilie>" +
            "<reisegruppeAnzahl>0</reisegruppeAnzahl><reisegruppeStaatsangehoerigkeit></reisegruppeStaatsangehoerigkeit>" +
            "<zahlungsreferenz>SCA-TX-998877</zahlungsreferenz><ausweisvermerk></ausweisvermerk>" +
            "<aufbewahrenBis>2028-04-13</aufbewahrenBis><loeschenSpaetestens>2028-07-13</loeschenSpaetestens>" +
            "</meldeschein>");
        Assert.True(XNode.DeepEquals(expected, record), record.ToString());
    }

    [Fact]
    public void Meldeschein_refuses_export_when_foreign_guest_fields_or_SCA_ref_are_missing()
    {
        var config = EnabledGermanyConfig();
        var badGuest = new ComplianceGuestSnapshot(
            "c-bad", "Smith", "Jane", "F", null, null, null, null, "GB", "GB", null, null,
            null, null, null, null, null, null, null, null,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [GermanyComplianceFields.MeldescheinMode] = "electronic-sca"
            });
        var stay = new ComplianceStaySnapshot(
            "b-bad", 2027, "102", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 12),
            "confirmed", 1, 0m, "c-bad", [badGuest]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
            new DateTime(2027, 4, 10, 15, 0, 0, DateTimeKind.Utc), "Hotel Lindenhof Berlin", 28, 40, [stay], []);

        var ex = Assert.Throws<ComplianceValidationException>(() =>
            _pack.GenerateObligation(GermanyComplianceRegistration.MeldescheinObligationId, ctx));
        var keys = ex.Validation.MissingItems.Select(m => m.FieldKey).ToHashSet();
        Assert.Contains("DateOfBirth", keys);
        Assert.Contains("City", keys);
        Assert.Contains("DocumentNumber", keys);
        Assert.Contains(GermanyComplianceFields.ResidenceAddress, keys);
        Assert.Contains(GermanyComplianceFields.PaymentReference, keys);
    }

    [Fact]
    public void Beherbergungsstatistik_generates_DATML_RAW_xml_enforces_10_bed_threshold_and_reports_room_days_for_25_plus_rooms()
    {
        var config = EnabledGermanyConfig(totalBeds: 40, totalRooms: 28);
        var stay = new ComplianceStaySnapshot(
            "b-stat", 2027, "101", new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 4),
            "checked-out", 2, 0m, "c-fr", [ForeignGuest("c-fr"), GermanGuest("c-de")]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 31),
            new DateTime(2027, 6, 5, 9, 0, 0, DateTimeKind.Utc), "Hotel Lindenhof Berlin", 28, 40, [stay], []);

        var doc = _pack.GenerateObligation(GermanyComplianceRegistration.BeherbergungsstatistikObligationId, ctx);
        Assert.Equal("de-estatistik-core-datml-raw-xml", doc.Format);
        Assert.Equal("beherbergungsstatistik-2027-05.xml", doc.FileName);

        var xdoc = XDocument.Parse(doc.Content);
        Assert.Equal("DATML-RAW", xdoc.Root!.Name.LocalName);
        var daten = xdoc.Root.Element("nachricht")!.Element("daten")!;
        Assert.Equal("40", daten.Element("angeboteneBetten")!.Value);
        Assert.Equal("28", daten.Element("angeboteneZimmer")!.Value);
        Assert.Equal("2", daten.Element("ankuenfteGesamt")!.Value);
        Assert.Equal("6", daten.Element("uebernachtungenGesamt")!.Value);
        Assert.Equal("3", daten.Element("belegteZimmertage")!.Value);
        Assert.Equal((28 * 31).ToString(), daten.Element("angeboteneZimmertage")!.Value);

        // Under 10 beds -> refused citing BeherbStatG § 3 Abs. 1
        var smallCfg = EnabledGermanyConfig(totalBeds: 8, totalRooms: 4);
        var smallVal = _pack.ValidateObligation(GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
            ctx with { Configuration = smallCfg, TotalBeds = 8, TotalRooms = 4 });
        Assert.False(smallVal.IsValid);
        Assert.Contains(smallVal.MissingItems, m => m.FieldKey == "Compliance.Germany.Beherbergungsstatistik.TotalBeds");
    }

    [Fact]
    public void CityTax_and_linked_EInvoice_validate_and_generate_expected_outputs()
    {
        var config = EnabledGermanyConfig();
        var stay = new ComplianceStaySnapshot(
            "b-ber-1", 2027, "201", new DateOnly(2027, 2, 10), new DateOnly(2027, 2, 13),
            "checked-out", 2, 22.50m, "c-fr", [ForeignGuest("c-fr"), GermanGuest("c-de", "BERUFLICH")]);

        var ctx = new ComplianceGenerationContext(
            config, new DateOnly(2027, 1, 1), new DateOnly(2027, 3, 31),
            new DateTime(2027, 4, 8, 9, 0, 0, DateTimeKind.Utc), "Hotel Lindenhof Berlin", 28, 40, [stay], []);

        var csv = _pack.GenerateObligation(GermanyComplianceRegistration.CityTaxObligationId, ctx);
        Assert.Equal("de-city-tax-periodic-csv", csv.Format);
        Assert.Contains("b-ber-1,2027-02-10,2027-02-13,3,2,3,3,BERUFLICH,22.50,EUR", csv.Content);
        Assert.Equal("berlin", csv.Summary["municipalityProfile"]);
        Assert.Equal(7.5m, csv.Summary["taxRatePercent"]);

        // Linked EN 16931 e-invoice validation requires BusinessEInvoice = true
        Assert.True(_pack.ValidateObligation(GermanyComplianceRegistration.EInvoiceObligationId, ctx).IsValid);
        var noEInv = EnabledGermanyConfig();
        noEInv.BusinessEInvoice = false;
        Assert.False(_pack.ValidateObligation(GermanyComplianceRegistration.EInvoiceObligationId, ctx with { Configuration = noEInv }).IsValid);
    }

    [Fact]
    public void Retention_rules_enforce_1y_BMG_meldeschein_and_8y_AO_147_invoices_only_when_enabled()
    {
        var cfg = EnabledGermanyConfig();
        var asOf = new DateOnly(2027, 6, 1);

        var regHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "reg-1", new DateOnly(2027, 4, 13), false, false, null, null, "DE", cfg),
            asOf);
        Assert.Contains(regHolds, h => h.RuleId == "compliance-de:bmg-meldeschein-1y" && h.RetentionYears == 1 && h.RetainUntil == new DateOnly(2028, 4, 13));

        // After 1 year from departure, BMG hold expires
        var expiredRegHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "reg-1", new DateOnly(2027, 4, 13), false, false, null, null, "DE", cfg),
            new DateOnly(2028, 4, 14));
        Assert.Empty(expiredRegHolds);

        // Invoices & city-tax bookings retained 8 years from calendar year-end (§ 147 Abs. 3–4 AO)
        var invHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.Invoice, "inv-1", new DateOnly(2027, 3, 1), true, false, null, null, "DE", cfg),
            asOf);
        Assert.Contains(invHolds, h => h.RuleId == "compliance-de:ao-147-8y" && h.RetentionYears == 8 && h.RetainUntil == new DateOnly(2035, 12, 31));
    }
}
