using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Billing.FatturaPA.Tests;

public sealed class FatturaPaTests
{
    // Valid Italian Partita IVA (check digit verified: 01234567897 -> sum=33, expected=(10-3)%10=7)
    private const string ValidPiva = "01234567897";
    private const string ValidSdiReg = "SUBM70N";

    private static readonly Lazy<XmlSchemaSet> OfficialSchema = new(LoadOfficialSchema);

    private static XmlSchemaSet LoadOfficialSchema()
    {
        var schemaDir = Path.Combine(AppContext.BaseDirectory, "Schemas");
        var fatturaXsd = Path.Combine(schemaDir, "Schema_VFPR12_v1.2.4.xsd");
        var xmldsigXsd = Path.Combine(schemaDir, "xmldsig-core-schema.xsd");

        var schemas = new XmlSchemaSet();
        schemas.XmlResolver = new OfflineSchemaResolver(xmldsigXsd);
        var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using (var fatReader = XmlReader.Create(fatturaXsd, readerSettings))
            schemas.Add("http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2", fatReader);
        schemas.Compile();
        return schemas;
    }

    private sealed class OfflineSchemaResolver(string xmldsigPath) : XmlUrlResolver
    {
        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (absoluteUri.AbsoluteUri.Contains("xmldsig-core-schema.xsd", StringComparison.OrdinalIgnoreCase))
            {
                var text = File.ReadAllText(xmldsigPath);
                var start = text.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
                if (start >= 0)
                {
                    var end = text.IndexOf("]>", start, StringComparison.Ordinal);
                    if (end > start) text = text[..start] + text[(end + 2)..];
                }
                return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            }
            throw new InvalidOperationException("Unexpected network schema fetch: " + absoluteUri);
        }
    }

    private static void AssertValidAgainstOfficialXsd(string xml)
    {
        var errors = new List<string>();
        var doc = XDocument.Parse(xml);
        doc.Validate(OfficialSchema.Value, (_, e) => errors.Add(e.Message));
        Assert.True(errors.Count == 0, "FatturaPA XSD v1.2.4 validation errors:\n" + string.Join("\n", errors));
    }

    private static SystemConfiguration ActiveConfig(string regime = "RF01") => new()
    {
        DefaultCurrency = "EUR",
        FatturaPa = new FatturaPaSettingsDto(
            Enabled: true,
            PartitaIva: ValidPiva,
            SdiRegistrationId: ValidSdiReg,
            RegimeFiscale: regime,
            CodiceFiscale: ValidPiva,
            DryRunOnly: true),
        Settings = new Dictionary<string, string>
        {
            ["HotelName"] = "Villa Annunziata S.r.l.",
            ["HotelAddress"] = "Via Roma 10",
            ["HotelPostalCode"] = "22010",
            ["HotelCity"] = "Como",
            ["HotelCountry"] = "IT"
        }
    };

    private static BillingPartySnapshotDto Seller() => new(
        Name: "Villa Annunziata S.r.l.",
        Street: "Via Roma 10",
        PostalCode: "22010",
        City: "Como",
        Country: "IT",
        VatNumber: "IT" + ValidPiva);

    [Fact]
    public void Inactive_by_default_and_validates_italian_piva_and_sdi_registration()
    {
        var format = new FatturaPaFormat();

        Assert.False(format.IsActive(new SystemConfiguration()));
        Assert.False(format.IsActive(new SystemConfiguration { FatturaPa = new FatturaPaSettingsDto(Enabled: false, PartitaIva: ValidPiva, SdiRegistrationId: ValidSdiReg) }));
        // Invalid Partita IVA check digit (last digit 8 instead of 7)
        Assert.False(format.IsActive(new SystemConfiguration { FatturaPa = new FatturaPaSettingsDto(Enabled: true, PartitaIva: "01234567898", SdiRegistrationId: ValidSdiReg) }));
        // Missing or invalid SDI registration ID
        Assert.False(format.IsActive(new SystemConfiguration { FatturaPa = new FatturaPaSettingsDto(Enabled: true, PartitaIva: ValidPiva, SdiRegistrationId: "") }));
        Assert.False(format.IsActive(new SystemConfiguration { FatturaPa = new FatturaPaSettingsDto(Enabled: true, PartitaIva: ValidPiva, SdiRegistrationId: "0000000") }));
        Assert.False(format.IsActive(new SystemConfiguration { FatturaPa = new FatturaPaSettingsDto(Enabled: true, PartitaIva: ValidPiva, SdiRegistrationId: "SHORT") }));
        // Invalid RegimeFiscale
        Assert.False(format.IsActive(new SystemConfiguration { FatturaPa = new FatturaPaSettingsDto(Enabled: true, PartitaIva: ValidPiva, SdiRegistrationId: ValidSdiReg, RegimeFiscale: "RF99") }));

        // Valid enabled config
        Assert.True(format.IsActive(ActiveConfig()));
    }

    [Fact]
    public void Generates_xsd_valid_TD01_invoice_with_vat_and_city_tax_N1_and_progressive_filename()
    {
        var format = new FatturaPaFormat();
        var doc = new BillingDocumentDto(
            Id: "doc-1",
            Type: BillingDocumentType.Invoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00042",
            Currency: "EUR",
            NetTotal: 205.00m,
            TaxTotal: 20.00m,
            CityTaxTotal: 5.00m,
            GrossTotal: 225.00m,
            IssuedUtc: new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            DueDate: new DateOnly(2026, 6, 29),
            Seller: Seller(),
            Payer: new BillingPartySnapshotDto(
                Name: "Azienda Milano S.p.A.",
                Street: "Corso Buenos Aires",
                StreetNumber: "15",
                PostalCode: "20124",
                City: "Milano",
                Country: "IT",
                VatNumber: "IT09876543210",
                SdiCode: "KRRH6B9",
                Kind: BillingPartyKind.Company),
            Lines:
            [
                new BillingLineDto("Room stay (2 nights)", 2, 100.00m, 200.00m, 20.00m, 220.00m, BillingTaxCategory.Standard, 10m),
                new BillingLineDto("Imposta di soggiorno", 2, 2.50m, 5.00m, 0m, 5.00m, BillingTaxCategory.CityTax, 0m, CityTax: true)
            ]);

        var result = format.Generate(doc, ActiveConfig());
        Assert.Equal($"IT{ValidPiva}_00042.xml", result.FileName);
        AssertValidAgainstOfficialXsd(result.Xml);

        Assert.Contains("<TipoDocumento>TD01</TipoDocumento>", result.Xml);
        Assert.Contains("<CodiceDestinatario>KRRH6B9</CodiceDestinatario>", result.Xml);
        Assert.Contains("<Natura>N1</Natura>", result.Xml);
        Assert.DoesNotContain("<DatiBollo>", result.Xml); // City tax EUR 5.00 <= 77.47
    }

    [Fact]
    public void Generates_xsd_valid_TD01_for_italian_pec_and_foreign_buyers()
    {
        var format = new FatturaPaFormat();

        var pecDoc = new BillingDocumentDto(
            Id: "doc-pec",
            Type: BillingDocumentType.Invoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00043",
            Currency: "EUR",
            NetTotal: 100.00m,
            TaxTotal: 10.00m,
            GrossTotal: 110.00m,
            IssuedUtc: new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            Seller: Seller(),
            Payer: new BillingPartySnapshotDto(
                Name: "Mario Rossi",
                Street: "Via Garibaldi 3",
                PostalCode: "20100",
                City: "Milano",
                Country: "IT",
                CodiceFiscale: "RSSMRA80A01F205X",
                Pec: "mario.rossi@pec.it",
                Kind: BillingPartyKind.Guest),
            Lines: [new BillingLineDto("Room stay", 1, 100.00m, 100.00m, 10.00m, 110.00m, BillingTaxCategory.Standard, 10m)]);

        var pecRes = format.Generate(pecDoc, ActiveConfig());
        AssertValidAgainstOfficialXsd(pecRes.Xml);
        Assert.Contains("<CodiceDestinatario>0000000</CodiceDestinatario>", pecRes.Xml);
        Assert.Contains("<PECDestinatario>mario.rossi@pec.it</PECDestinatario>", pecRes.Xml);

        var foreignDoc = pecDoc with
        {
            Number = "2026-00044",
            Payer = new BillingPartySnapshotDto(
                Name: "Agalistic GmbH",
                Street: "Bahnhofstrasse 1",
                PostalCode: "8001",
                City: "Zurich",
                Country: "CH",
                VatNumber: "CHE123456789",
                Kind: BillingPartyKind.Company)
        };
        var foreignRes = format.Generate(foreignDoc, ActiveConfig());
        AssertValidAgainstOfficialXsd(foreignRes.Xml);
        Assert.Contains("<CodiceDestinatario>XXXXXXX</CodiceDestinatario>", foreignRes.Xml);
        Assert.Contains("<CAP>00000</CAP>", foreignRes.Xml);
        Assert.Contains("<Nazione>CH</Nazione>", foreignRes.Xml);
    }

    [Fact]
    public void Generates_xsd_valid_TD02_prepayment_TD04_credit_note_and_bollo_virtuale_rule()
    {
        var format = new FatturaPaFormat();

        // TD02 Prepayment with VAT
        var prepay = new BillingDocumentDto(
            Id: "doc-pre",
            Type: BillingDocumentType.PrepaymentInvoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00001",
            Currency: "EUR",
            NetTotal: 100.00m,
            TaxTotal: 10.00m,
            GrossTotal: 110.00m,
            IssuedUtc: new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc),
            Seller: Seller(),
            Payer: new BillingPartySnapshotDto(Name: "Mario Rossi", Street: "Via Garibaldi 3", PostalCode: "20100", City: "Milano", Country: "IT", CodiceFiscale: "RSSMRA80A01F205X"),
            Lines: [new BillingLineDto("Acconto soggiorno", 1, 100.00m, 100.00m, 10.00m, 110.00m, BillingTaxCategory.Standard, 10m)]);
        var preRes = format.Generate(prepay, ActiveConfig(), progressiveId: "A0001");
        Assert.Equal($"IT{ValidPiva}_A0001.xml", preRes.FileName);
        AssertValidAgainstOfficialXsd(preRes.Xml);
        Assert.Contains("<TipoDocumento>TD02</TipoDocumento>", preRes.Xml);

        // TD04 Credit note with DatiFattureCollegate
        var credit = prepay with
        {
            Type = BillingDocumentType.CreditNote,
            Number = "2026-00002",
            RelatedNumber = "2026-00001"
        };
        var crRes = format.Generate(credit, ActiveConfig());
        AssertValidAgainstOfficialXsd(crRes.Xml);
        Assert.Contains("<TipoDocumento>TD04</TipoDocumento>", crRes.Xml);
        Assert.Contains("<IdDocumento>2026-00001</IdDocumento>", crRes.Xml);

        // Bollo virtuale threshold: 77.47 -> NO bollo; 77.48 -> BolloVirtuale SI + 2.00
        var atThreshold = prepay with
        {
            Type = BillingDocumentType.PrepaymentInvoice,
            NetTotal = 77.47m, TaxTotal = 0m, GrossTotal = 77.47m,
            Lines = [new BillingLineDto("Deposito cauzionale", 1, 77.47m, 77.47m, 0m, 77.47m, BillingTaxCategory.OutsideScope, 0m, "Deposito fuori campo IVA")]
        };
        var resNoBollo = format.Generate(atThreshold, ActiveConfig());
        AssertValidAgainstOfficialXsd(resNoBollo.Xml);
        Assert.DoesNotContain("<DatiBollo>", resNoBollo.Xml);

        var aboveThreshold = atThreshold with
        {
            NetTotal = 77.48m, GrossTotal = 77.48m,
            Lines = [new BillingLineDto("Deposito cauzionale", 1, 77.48m, 77.48m, 0m, 77.48m, BillingTaxCategory.OutsideScope, 0m, "Deposito fuori campo IVA")]
        };
        var resWithBollo = format.Generate(aboveThreshold, ActiveConfig());
        AssertValidAgainstOfficialXsd(resWithBollo.Xml);
        Assert.Contains("<BolloVirtuale>SI</BolloVirtuale>", resWithBollo.Xml);
        Assert.Contains("<ImportoBollo>2.00</ImportoBollo>", resWithBollo.Xml);
        Assert.Contains("<Natura>N2.2</Natura>", resWithBollo.Xml);
    }

    [Fact]
    public void Generates_xsd_valid_TD01_final_invoice_with_prepayment_deduction_and_linked_reference()
    {
        var format = new FatturaPaFormat();
        var finalDoc = new BillingDocumentDto(
            Id: "doc-final",
            Type: BillingDocumentType.FinalInvoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00055",
            Currency: "EUR",
            NetTotal: 100.00m,
            TaxTotal: 10.00m,
            GrossTotal: 110.00m,
            IssuedUtc: new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            Seller: Seller(),
            Payer: new BillingPartySnapshotDto(Name: "Mario Rossi", Street: "Via Garibaldi 3", PostalCode: "20100", City: "Milano", Country: "IT", CodiceFiscale: "RSSMRA80A01F205X"),
            Lines:
            [
                new BillingLineDto("Room stay (2 nights)", 2, 100.00m, 200.00m, 20.00m, 220.00m, BillingTaxCategory.Standard, 10m),
                new BillingLineDto("Less prepayment 2026-00001", 1, -100.00m, -100.00m, -10.00m, -110.00m, BillingTaxCategory.Standard, 10m, ChargeKind: LedgerChargeKind.PrepaymentDeduction)
            ],
            PrepaymentDeductions:
            [
                new BillingPrepaymentDeductionDto("doc-pre", "2026-00001", 100.00m, 10.00m, 110.00m, 10m, BillingTaxCategory.Standard)
            ]);

        var res = format.Generate(finalDoc, ActiveConfig());
        AssertValidAgainstOfficialXsd(res.Xml);
        Assert.Contains("<TipoDocumento>TD01</TipoDocumento>", res.Xml);
        Assert.Contains("<IdDocumento>2026-00001</IdDocumento>", res.Xml);
        Assert.Contains("<ImponibileImporto>100.00</ImponibileImporto>", res.Xml);
    }

    [Fact]
    public async Task Sdi_transmission_is_disabled_and_dry_run_only()
    {
        var format = new FatturaPaFormat();
        var sdi = new SdiDryRunTransmissionService();
        var cfg = ActiveConfig();

        Assert.False(sdi.IsLiveTransmissionEnabled(cfg));
        var doc = new BillingDocumentDto(
            Id: "doc-sdi",
            Type: BillingDocumentType.Invoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00050",
            Currency: "EUR",
            NetTotal: 100.00m,
            TaxTotal: 10.00m,
            GrossTotal: 110.00m,
            IssuedUtc: new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            Seller: Seller(),
            Payer: new BillingPartySnapshotDto(Name: "Mario Rossi", Street: "Via Garibaldi 3", PostalCode: "20100", City: "Milano", Country: "IT", CodiceFiscale: "RSSMRA80A01F205X"),
            Lines: [new BillingLineDto("Stay", 1, 100.00m, 100.00m, 10.00m, 110.00m, BillingTaxCategory.Standard, 10m)]);
        var xml = format.Generate(doc, cfg);
        var result = await sdi.TransmitAsync(xml, cfg);

        Assert.False(result.Transmitted);
        Assert.True(result.DryRun);
        Assert.Equal("DryRun", result.Status);
    }

    [Fact]
    public void Refuses_missing_seller_or_buyer_address_fields_without_inventing_placeholders()
    {
        var format = new FatturaPaFormat();
        var cfg = ActiveConfig();
        cfg.Settings!.Remove("HotelAddress");
        cfg.Settings!.Remove("HotelPostalCode");

        var doc = new BillingDocumentDto(
            Id: "doc-missing",
            Type: BillingDocumentType.Invoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00099",
            Currency: "EUR",
            NetTotal: 100m,
            TaxTotal: 10m,
            GrossTotal: 110m,
            IssuedUtc: new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc),
            Seller: new BillingPartySnapshotDto(Name: "Villa Annunziata S.r.l.", City: "Como", Country: "IT"),
            Payer: new BillingPartySnapshotDto(Name: "Mario Rossi", Country: "IT"),
            Lines: [new BillingLineDto("Room", 1, 100m, 100m, 10m, 110m, BillingTaxCategory.Standard, 10m)]);

        var ex = Assert.Throws<InvalidOperationException>(() => format.Generate(doc, cfg));
        Assert.Contains("Seller.Street", ex.Message);
        Assert.Contains("Seller.PostalCode", ex.Message);
        Assert.Contains("Buyer.Street", ex.Message);
        Assert.Contains("Buyer.PostalCode", ex.Message);
        Assert.Contains("Buyer.City", ex.Message);
    }

    [Fact]
    public void Virtual_bollo_settings_control_xml_flag_and_customer_recharge_line()
    {
        var format = new FatturaPaFormat();
        var doc = new BillingDocumentDto(
            Id: "doc-bollo-cfg",
            Type: BillingDocumentType.Invoice,
            State: BillingDocumentState.Issued,
            Number: "2026-00100",
            Currency: "EUR",
            NetTotal: 80m,
            TaxTotal: 0m,
            CityTaxTotal: 80m,
            GrossTotal: 80m,
            IssuedUtc: new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc),
            Seller: Seller(),
            Payer: new BillingPartySnapshotDto(Name: "Mario Rossi", Street: "Via Garibaldi 3", PostalCode: "20100", City: "Milano", Country: "IT", CodiceFiscale: "RSSMRA80A01F205X"),
            Lines: [new BillingLineDto("City tax", 1, 80m, 80m, 0m, 80m, BillingTaxCategory.CityTax, 0m, CityTax: true)]);

        // 1. ApplyVirtualBollo = false -> no DatiBollo in XML and no additional line
        var cfgApplyOff = ActiveConfig();
        cfgApplyOff.FatturaPa = cfgApplyOff.FatturaPa! with { ApplyVirtualBollo = false, RechargeBolloToCustomer = true };
        var resOff = format.Generate(doc, cfgApplyOff);
        AssertValidAgainstOfficialXsd(resOff.Xml);
        Assert.DoesNotContain("<DatiBollo>", resOff.Xml);
        Assert.Empty(format.GetAdditionalInvoiceLines(doc, cfgApplyOff));

        // 2. ApplyVirtualBollo = true, RechargeBolloToCustomer = false (defaults) -> DatiBollo present, no recharge line
        var cfgDefault = ActiveConfig();
        var resDefault = format.Generate(doc, cfgDefault);
        AssertValidAgainstOfficialXsd(resDefault.Xml);
        Assert.Contains("<BolloVirtuale>SI</BolloVirtuale>", resDefault.Xml);
        Assert.Contains("<ImportoBollo>2.00</ImportoBollo>", resDefault.Xml);
        Assert.Empty(format.GetAdditionalInvoiceLines(doc, cfgDefault));

        // 3. ApplyVirtualBollo = true, RechargeBolloToCustomer = true -> contributes EUR 2.00 out-of-scope line
        var cfgRecharge = ActiveConfig();
        cfgRecharge.FatturaPa = cfgRecharge.FatturaPa! with { ApplyVirtualBollo = true, RechargeBolloToCustomer = true };
        var extras = format.GetAdditionalInvoiceLines(doc, cfgRecharge);
        var line = Assert.Single(extras);
        Assert.Equal(2.00m, line.Amount);
        Assert.Equal(BillingTaxCategory.OutsideScope, line.TaxCategory);
    }
}
