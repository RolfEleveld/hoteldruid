using System.Xml.Linq;
using HotelDruid.Compliance.Spain;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Spain.Tests;

public sealed class SpainCompliancePackTests
{
    private readonly SpainCompliancePack _pack = new();

    private static SystemConfiguration EnabledSpainConfig(string policeChannel = "ses-hospedajes") => new()
    {
        CountryCode = "ES",
        DefaultCurrency = "EUR",
        Compliance = new CountryComplianceSettingsDto
        {
            Spain = new SpainComplianceSettingsDto
            {
                Enabled = true,
                Hospedajes = new SpainHospedajesSettingsDto
                {
                    Enabled = true,
                    Channel = policeChannel,
                    LandlordCode = "ARR-000123",
                    EstablishmentCode = "EST-08001",
                    CommunicationType = "PV"
                },
                IneEoh = new SpainIneEohSettingsDto
                {
                    Enabled = true,
                    EstablishmentOrderNumber = "08019001",
                    InformantEmail = "stats@hotel-barcelona.example",
                    ProvinceCode = "08",
                    Category = "4*",
                    TotalRooms = 30,
                    TotalBeds = 60
                },
                VeriFactu = new SpainVeriFactuSettingsDto
                {
                    Enabled = true,
                    IssuerNif = "B12345678",
                    IssuerName = "Hotel Barcelona SL",
                    Mode = "verifactu",
                    SystemId = "HD",
                    SystemVersion = "1.0"
                },
                TouristTax = new SpainTouristTaxSettingsDto
                {
                    Enabled = true,
                    RegionProfile = "catalonia-ieet",
                    TourismRegistryNumber = "HB-004321",
                    TaxId = "B12345678",
                    MunicipalityName = "Barcelona",
                    ReportingPeriod = "semiannual",
                    MaxTaxableNightsPerStay = 7
                }
            }
        }
    };

    private static ComplianceGuestSnapshot CompleteSpanishGuest(string id = "c-es") => new(
        ClientId: id, LastName: "García", FirstName: "Lucía", Gender: "M",
        DateOfBirth: new DateTime(1991, 5, 10),
        BirthCity: "Madrid", BirthRegion: "MD", BirthNation: "ES",
        Nationality: "ES", Nation: "ES", Region: "Madrid", City: "Madrid",
        DocumentType: "NIF", DocumentNumber: "12345678Z",
        DocumentExpiry: new DateTime(2030, 5, 10),
        DocumentCity: "Madrid", DocumentRegion: "MD", DocumentNation: "ES",
        TaxCode: null, VatNumber: null,
        ComplianceFields: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [SpainComplianceFields.SecondSurname] = "López",
            [SpainComplianceFields.DocumentSupportNumber] = "AAA123456",
            [SpainComplianceFields.StreetAddress] = "Calle Mayor 10",
            [SpainComplianceFields.PostalCode] = "28013",
            [SpainComplianceFields.ContactPhoneOrEmail] = "lucia@example.es",
            [SpainComplianceFields.PaymentMethod] = "TARJT"
        });

    [Fact]
    public void SesHospedajes_Mossos_and_Ertzaintza_channels_generate_expected_outputs_and_refuse_missing_RD933_fields()
    {
        var cfg = EnabledSpainConfig("ses-hospedajes");
        var stay = new ComplianceStaySnapshot(
            "b-es-1", 2027, "101", new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 4),
            "checked-in", 1, 14.85m, "c-es", [CompleteSpanishGuest()]);
        var ctx = new ComplianceGenerationContext(
            cfg, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 1),
            new DateTime(2027, 6, 1, 15, 0, 0, DateTimeKind.Utc), "Hotel Barcelona SL", 30, 60, [stay], []);

        // 1. SES.HOSPEDAJES XML
        var ses = _pack.GenerateObligation(SpainComplianceRegistration.HospedajesObligationId, ctx);
        Assert.Equal("es-ses-hospedajes-xml", ses.Format);
        var xdoc = XDocument.Parse(ses.Content);
        Assert.Contains("ARR-000123", ses.Content);
        Assert.Contains("<tipoPago>TARJT</tipoPago>", ses.Content);
        Assert.Contains("<apellido2>López</apellido2>", ses.Content);

        // 2. Mossos d'Esquadra (Catalonia) channel override
        var mossos = _pack.GenerateObligation(SpainComplianceRegistration.HospedajesObligationId, ctx with { RegionalChannelOverride = "mossos" });
        Assert.Equal("es-mossos-viatgers-txt", mossos.Format);
        Assert.Contains("2|12345678Z|NIF|García|López|Lucía|", mossos.Content);

        // 3. Ertzaintza (Basque Country) channel override
        var ertz = _pack.GenerateObligation(SpainComplianceRegistration.HospedajesObligationId, ctx with { RegionalChannelOverride = "ertzaintza" });
        Assert.Equal("es-ertzaintza-viajeros-txt", ertz.Format);
        Assert.Contains("2|12345678Z|NIF|García|López|Lucía|", ertz.Content);

        // 4. Missing payment method / address refused for SES.HOSPEDAJES
        var badGuest = CompleteSpanishGuest("c-bad") with { ComplianceFields = new Dictionary<string, string>() };
        var badCtx = ctx with { Stays = [stay with { Guests = [badGuest] }] };
        var ex = Assert.Throws<ComplianceValidationException>(() =>
            _pack.GenerateObligation(SpainComplianceRegistration.HospedajesObligationId, badCtx));
        Assert.Contains(ex.Validation.MissingItems, m => m.FieldKey == SpainComplianceFields.PaymentMethod);
        Assert.Contains(ex.Validation.MissingItems, m => m.FieldKey == SpainComplianceFields.SecondSurname);
    }

    [Fact]
    public void VeriFactu_chains_SHA256_hashes_per_Orden_HAC_1177_2024_and_builds_AEAT_QR_urls()
    {
        var cfg = EnabledSpainConfig();
        var s1 = new ComplianceStaySnapshot("b-1", 2027, "101", new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 3), "checked-out", 1, 100.00m, "c-es", [CompleteSpanishGuest()]);
        var s2 = new ComplianceStaySnapshot("b-2", 2027, "102", new DateOnly(2027, 6, 2), new DateOnly(2027, 6, 4), "checked-out", 1, 150.00m, "c-es", [CompleteSpanishGuest()]);
        var ctx = new ComplianceGenerationContext(
            cfg, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 30),
            new DateTime(2027, 6, 30, 12, 0, 0, DateTimeKind.Utc), "Hotel Barcelona SL", 30, 60, [s1, s2], []);

        var doc = _pack.GenerateObligation(SpainComplianceRegistration.VeriFactuObligationId, ctx);
        Assert.Equal("es-verifactu-xml", doc.Format);
        Assert.Equal(2, doc.RecordCount);

        var xdoc = XDocument.Parse(doc.Content);
        var registros = xdoc.Descendants("RegistroAlta").ToList();
        Assert.Equal(2, registros.Count);

        // First record has PrimerRegistro = S
        Assert.Equal("S", registros[0].Element("Encadenamiento")!.Element("PrimerRegistro")!.Value);
        var hash1 = registros[0].Element("Huella")!.Value;
        Assert.Equal(64, hash1.Length);

        // Second record chains hash1 in RegistroAnterior/Huella
        Assert.Equal(hash1, registros[1].Element("Encadenamiento")!.Element("RegistroAnterior")!.Element("Huella")!.Value);
        var hash2 = registros[1].Element("Huella")!.Value;
        Assert.NotEqual(hash1, hash2);

        // Official AEAT ValidarQR URL present on each record
        Assert.StartsWith(VeriFactuFormatter.AeatQrBaseUrl + "?nif=B12345678", registros[0].Element("CodigoQRUrl")!.Value);
    }

    [Fact]
    public void IneEoh_TouristTax_7_night_cap_and_3y_6y_retention_work_as_specified()
    {
        var cfg = EnabledSpainConfig();
        // 10-night stay in Barcelona -> Catalonia IEET caps at 7 taxable nights, 3 capped nights
        var stay = new ComplianceStaySnapshot(
            "b-ieet", 2027, "201", new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 11),
            "checked-out", 1, 34.65m, "c-es", [CompleteSpanishGuest()]);
        var ctx = new ComplianceGenerationContext(
            cfg, new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 31),
            new DateTime(2027, 6, 5, 9, 0, 0, DateTimeKind.Utc), "Hotel Barcelona SL", 30, 60, [stay], []);

        var ine = _pack.GenerateObligation(SpainComplianceRegistration.IneEohObligationId, ctx);
        Assert.Equal("es-ine-eoh-xml", ine.Format);
        Assert.Contains("<NUMERO_ORDEN>08019001</NUMERO_ORDEN>", ine.Content);

        var ieet = _pack.GenerateObligation(SpainComplianceRegistration.TouristTaxObligationId, ctx);
        Assert.Equal(7, ieet.Summary["taxablePersonNights"]);
        Assert.Equal(3, ieet.Summary["cappedPersonNights"]);

        // Retention: 3 years RD 933/2021 for guest registration, 6 years CCom Art. 30 for invoices
        var regHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.GuestRegistration, "r-1", new DateOnly(2027, 5, 11), false, false, null, null, "ES", cfg),
            new DateOnly(2027, 6, 1));
        Assert.Contains(regHolds, h => h.RuleId == "compliance-es:rd933-3y" && h.RetainUntil == new DateOnly(2030, 5, 11));

        var invHolds = _pack.EvaluateRetention(
            new PrivacyRetentionContext(PrivacyRecordCategory.Invoice, "i-1", new DateOnly(2027, 5, 11), true, false, null, null, "ES", cfg),
            new DateOnly(2027, 6, 1));
        Assert.Contains(invHolds, h => h.RuleId == "compliance-es:ccom-6y" && h.RetainUntil == new DateOnly(2033, 12, 31));
    }
}
