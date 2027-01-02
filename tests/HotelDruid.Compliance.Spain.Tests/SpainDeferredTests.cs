using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    private static X509Certificate2 CreateTestCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=Hotel Bilbao Test TicketBAI, O=Hotel Bilbao SL, C=ES", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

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
        Assert.NotNull(xml.Root);
        Assert.Contains("EncadenamientoFacturaAnterior", doc.Content);
        Assert.Contains("TBAI-B48123456-100527-", doc.Content);
        Assert.Contains("SignaturePolicyIdentifier", doc.Content);
        Assert.Equal(2, doc.RecordCount);
    }

    [Theory]
    [InlineData("araba", "https://ticketbai.araba.eus/tbai/sinadura/", "4Vk3uExj7tGn9DyUCPDsV9HRmK6KZfYdRiW3StOjcQA=")]
    [InlineData("gipuzkoa", "https://www.gipuzkoa.eus/TicketBAI/sinadura", "4LDJbY5hqHHHX858s9QV1P8yVGzo6H23P/iNRRv+PnQ=")]
    public void TicketBai_x509_xades_epes_signs_and_verifies_with_certificate_and_detects_tampering(
        string province, string expectedPolicyUri, string expectedPolicyHash)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "hd-tbai-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var pfxPath = Path.Combine(tempDir, "test-ticketbai.pfx");
        const string pfxPassword = "test-tbai-password";
        try
        {
            using var cert = CreateTestCertificate();
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pfx, pfxPassword));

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
                            SignerProvider = "x509-xades-epes",
                            CertificatePath = pfxPath,
                            CertificatePassword = pfxPassword
                        }
                    }
                }
            };

            var inv = new ComplianceInvoiceCityTaxSnapshot("d1", "F2027-101", new DateOnly(2027, 5, 10), "b1", 0m, "EUR", 100m, 10m, 110m);
            var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 10),
                new DateTime(2027, 5, 10, 19, 0, 0, DateTimeKind.Utc), "Hotel Bilbao", 15, 30, [], [inv],
                VatRateTable: EsVatTable());

            var doc = _pack.GenerateObligation(SpainComplianceRegistration.TicketBaiObligationId, ctx);
            Assert.Equal("x509-xades-epes", doc.Summary["signerProvider"]);
            Assert.Equal(false, doc.Summary["signerSimulated"]);
            Assert.Equal(true, doc.Summary["policyHashVerified"]);

            var batchDoc = XDocument.Parse(doc.Content, LoadOptions.PreserveWhitespace);
            XNamespace t = "urn:ticketbai:emision";
            XNamespace ds = "http://www.w3.org/2000/09/xmldsig#";
            XNamespace xades = "http://uri.etsi.org/01903/v1.3.2#";

            var ticketBaiEl = batchDoc.Descendants(t + "TicketBai").Single();
            var signedTicketBaiXml = ticketBaiEl.ToString(SaveOptions.DisableFormatting);

            // Real cryptographic XAdES-EPES signature verification passes
            Assert.True(X509TicketBaiXadesSigner.VerifyEnvelopedXadesSignature(signedTicketBaiXml));
            Assert.True(X509TicketBaiXadesSigner.VerifyEnvelopedXadesSignature(signedTicketBaiXml, cert));

            // Policy identifier, policy hash, SigningCertificateV2, and X509Certificate present
            Assert.Equal(expectedPolicyUri, ticketBaiEl.Descendants(xades + "Identifier").Single().Value);
            Assert.Equal(expectedPolicyHash, ticketBaiEl.Descendants(xades + "SigPolicyHash").Single().Element(ds + "DigestValue")!.Value);
            Assert.NotNull(ticketBaiEl.Descendants(xades + "SigningCertificateV2").SingleOrDefault());
            Assert.NotNull(ticketBaiEl.Descendants(ds + "X509Certificate").SingleOrDefault());

            // TBAI ID uses the first 13 characters of the real ds:SignatureValue
            var sigVal = ticketBaiEl.Descendants(ds + "SignatureValue").Single().Value;
            var tbaiId = batchDoc.Descendants("TicketBaiEntry").Single().Attribute("tbaiId")!.Value;
            Assert.Contains(sigVal[..13], tbaiId);

            // Tampering with invoice total MUST invalidate the signature
            var tampered = signedTicketBaiXml.Replace("<ImporteTotalFactura>110.00</ImporteTotalFactura>", "<ImporteTotalFactura>999.00</ImporteTotalFactura>");
            Assert.False(X509TicketBaiXadesSigner.VerifyEnvelopedXadesSignature(tampered));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TicketBai_x509_signer_rejects_missing_certificate_path()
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
                        Province = "araba",
                        IssuerNif = "B48123456",
                        IssuerName = "Hotel Bilbao SL",
                        LicenseTbai = "TBAI-LIC-0001",
                        DeveloperNif = "B20987654",
                        SignerProvider = "x509-xades-epes",
                        CertificatePath = null
                    }
                }
            }
        };

        var ctx = new ComplianceGenerationContext(cfg, new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 10),
            new DateTime(2027, 5, 10, 19, 0, 0, DateTimeKind.Utc), "Hotel Bilbao", 15, 30, [], [],
            VatRateTable: EsVatTable());

        var validation = _pack.ValidateObligation(SpainComplianceRegistration.TicketBaiObligationId, ctx);
        Assert.False(validation.IsValid);
        Assert.Contains(validation.MissingItems, m => m.FieldKey == "Compliance.Spain.TicketBai.CertificatePath");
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
