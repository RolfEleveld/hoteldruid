using System.Security.Cryptography;
using System.Security.Cryptography.Xml;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using HotelDruid.Compliance.Italy;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy.Tests;

public sealed class ItalyDeferredTests
{
    private readonly ItalyCompliancePack _pack = new();

    private static ComplianceTaxRateTable ItVatTable() => new()
    {
        CountryCode = "IT",
        MunicipalityKey = "it-vat",
        MunicipalityName = "Italia — IVA",
        Status = "verify",
        Currency = "EUR",
        Periods =
        [
            new ComplianceTaxRatePeriod
            {
                EffectiveFrom = new DateOnly(2013, 10, 1),
                Rates =
                [
                    new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "IVA 10%", RateType = "percentage", Amount = 10m },
                    new ComplianceTaxRateRule { CategoryCode = "standard", Label = "IVA 22%", RateType = "percentage", Amount = 22m }
                ]
            }
        ]
    };

    [Fact]
    public void AlloggiatiWeb_verified_creafile_spec_has_no_trailing_crlf_and_orders_capo_before_members()
    {
        var cfg = new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    AlloggiatiWeb = new AlloggiatiWebSettingsDto
                    {
                        Enabled = true,
                        StructureCode = "RM12345",
                        Username = "villa_annunziata",
                        QuesturaProvince = "RM"
                    }
                }
            }
        };

        var member = new ComplianceGuestSnapshot(
            "g-member", "Bianchi", "Anna", "F", new DateTime(1995, 6, 15),
            "Roma", "RM", "IT", "IT", "IT", "RM", "Roma", null, null, null, null, null, null, null, null,
            new Dictionary<string, string>
            {
                [ItalyComplianceFields.GuestRole] = "19",
                [ItalyComplianceFields.BirthNationCode] = "100000100",
                [ItalyComplianceFields.BirthPlaceCode] = "405058091",
                [ItalyComplianceFields.CitizenshipCode] = "100000100"
            });

        var capo = new ComplianceGuestSnapshot(
            "g-capo", "Bianchi", "Marco", "M", new DateTime(1990, 3, 10),
            "Roma", "RM", "IT", "IT", "IT", "RM", "Roma", "IDENT", "CA12345AA", null, null, null, null, null, null,
            new Dictionary<string, string>
            {
                [ItalyComplianceFields.GuestRole] = "17",
                [ItalyComplianceFields.BirthNationCode] = "100000100",
                [ItalyComplianceFields.BirthPlaceCode] = "405058091",
                [ItalyComplianceFields.CitizenshipCode] = "100000100",
                [ItalyComplianceFields.DocumentTypeCode] = "IDENT",
                [ItalyComplianceFields.DocumentIssuePlaceCode] = "405058091"
            });

        // Deliberately pass member BEFORE capo to verify CREAFILE.pdf p. 6 ordering
        var stay = new ComplianceStaySnapshot("b1", 2027, "101", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 12),
            "confirmed", 2, 0m, "g-capo", [member, capo]);

        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
            new DateTime(2027, 4, 10, 18, 0, 0, DateTimeKind.Utc), "Villa Annunziata", 10, 20, [stay], []);

        var doc = _pack.GenerateObligation(ItalyComplianceRegistration.AlloggiatiObligationId, ctx);

        // CREAFILE.pdf pp. 6-7: NO trailing CRLF after the last line
        Assert.False(doc.Content.EndsWith("\r\n", StringComparison.Ordinal));
        var lines = doc.Content.Split("\r\n");
        Assert.Equal(2, lines.Length);
        Assert.Equal(168, lines[0].Length);
        Assert.Equal(168, lines[1].Length);
        Assert.StartsWith("17", lines[0], StringComparison.Ordinal); // Capo Famiglia first
        Assert.StartsWith("19", lines[1], StringComparison.Ordinal); // Familiare immediately after

        // Privacy index must match the ordered records
        var privacy = _pack.GetDocumentPrivacy(ItalyComplianceRegistration.AlloggiatiObligationId, doc, ctx);
        Assert.NotNull(privacy);
        Assert.Equal(2, privacy!.Segments.Count);
        Assert.Contains("g-capo", privacy.Segments[0].ClientIds);
        Assert.Contains("g-member", privacy.Segments[1].ClientIds);
    }

    [Fact]
    public void Corrispettivi_generates_cor10_xml_with_runtime_vat_and_refuses_when_missing()
    {
        var cfg = new SystemConfiguration
        {
            CountryCode = "IT",
            Compliance = new CountryComplianceSettingsDto
            {
                Italy = new ItalyComplianceSettingsDto
                {
                    Enabled = true,
                    Corrispettivi = new ItalyCorrispettiviSettingsDto
                    {
                        Enabled = true,
                        ProcedureMode = "rt",
                        VatNumber = "12345678901",
                        DeviceId = "RT-VA-0001"
                    }
                }
            }
        };

        var inv = new ComplianceInvoiceCityTaxSnapshot("doc-1", "2027-001", new DateOnly(2027, 4, 10), "b1", 12m, "EUR",
            NetTotal: 200m, TaxTotal: 20m, GrossTotal: 220m);
        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 10),
            new DateTime(2027, 4, 10, 22, 0, 0, DateTimeKind.Utc), "Villa Annunziata", 10, 20, [], [inv],
            VatRateTable: ItVatTable());

        var doc = _pack.GenerateObligation(ItalyComplianceRegistration.CorrispettiviObligationId, ctx);
        Assert.Equal(CorrispettiviFormatter.Format, doc.Format);
        Assert.True(doc.DryRun);
        Assert.Equal(true, doc.Summary["providerSimulated"]);
        Assert.Equal(10m, doc.Summary["vatRatePercent"]);
        Assert.Equal(220m, doc.Summary["grossTotal"]);

        var xml = XDocument.Parse(doc.Content);
        Assert.Equal("COR10", xml.Root!.Attribute("versione")?.Value);
        Assert.Equal("12345678901", doc.Summary["vatNumber"]);
        Assert.Contains("RT-VA-0001", doc.Content);

        // Validate against official Agenzia delle Entrate CorrispettiviTypes_v1.0.xsd
        // (Attach an enveloped test ds:Signature because live RT hardware signs the DatiCorrispettivi payload)
        var signedDoc = new XmlDocument { PreserveWhitespace = true };
        signedDoc.LoadXml(doc.Content);
        using (var rsa = RSA.Create(2048))
        {
            var signedXml = new SignedXml(signedDoc) { SigningKey = rsa };
            var reference = new Reference("") { DigestMethod = SignedXml.XmlDsigSHA256Url };
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            signedXml.AddReference(reference);
            signedXml.ComputeSignature();
            signedDoc.DocumentElement!.AppendChild(signedDoc.ImportNode(signedXml.GetXml(), true));
        }

        var schemaDir = Path.Combine(AppContext.BaseDirectory, "Schemas");
        var schemas = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
        schemas.Add(null, Path.Combine(schemaDir, "CorrispettiviTypes_v1.0.xsd"));
        var xsdErrors = new List<string>();
        var xSigned = XDocument.Parse(signedDoc.OuterXml);
        xSigned.Validate(schemas, (_, e) => xsdErrors.Add(e.Message));
        Assert.Empty(xsdErrors);

        // Missing VAT table => refused ("empty is empty")
        var noVat = _pack.ValidateObligation(ItalyComplianceRegistration.CorrispettiviObligationId, ctx with { VatRateTable = null });
        Assert.False(noVat.IsValid);
        Assert.Contains(noVat.MissingItems, m => m.FieldKey.Contains("it-vat"));
    }
}
