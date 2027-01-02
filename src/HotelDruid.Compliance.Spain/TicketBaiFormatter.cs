using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

/// <summary>
/// Provincial TicketBAI XAdES-EPES signature policy metadata.
/// - Araba: verified from https://web.araba.eus/eu/ogasuna/ticketbai/dokumentazio-teknikoa and live PDF SHA-256.
/// - Gipuzkoa: verified from https://www.gipuzkoa.eus/eu/web/ogasuna/ticketbai/dokumentazioa-eta-araudia.
/// - Bizkaia: URI verified from batuz.eus; SHA-256 hash marked unverified (portal blocks automated PDF fetch)
///   and can be overridden via SpainTicketBaiSettingsDto.PolicyHashOverride.
/// </summary>
public sealed record TicketBaiPolicyInfo(string IdentifierUri, string Sha256DigestBase64, bool HashVerified);

public static class TicketBaiSignaturePolicies
{
    public static TicketBaiPolicyInfo Resolve(string province, string? hashOverride = null)
    {
        var basePolicy = province.Trim().ToLowerInvariant() switch
        {
            "araba" => new TicketBaiPolicyInfo(
                "https://ticketbai.araba.eus/tbai/sinadura/",
                "4Vk3uExj7tGn9DyUCPDsV9HRmK6KZfYdRiW3StOjcQA=",
                HashVerified: true),
            "gipuzkoa" => new TicketBaiPolicyInfo(
                "https://www.gipuzkoa.eus/TicketBAI/sinadura",
                "4LDJbY5hqHHHX858s9QV1P8yVGzo6H23P/iNRRv+PnQ=",
                HashVerified: true),
            "bizkaia" => new TicketBaiPolicyInfo(
                "https://www.batuz.eus/fitxategiak/batuz/ticketbai/sinadura_elektronikoaren_zehaztapenak_especificaciones_de_la_firma_electronica_v1_0.pdf",
                "K2baIY0fk8jbkPHkffk5F5C46O5VuzDwH21dAovjVRs=", // UNVERIFIED for v1.0 (verify against live Bizkaia PDF before production)
                HashVerified: false),
            _ => throw new InvalidOperationException($"Unsupported TicketBAI province '{province}'.")
        };

        return string.IsNullOrWhiteSpace(hashOverride)
            ? basePolicy
            : basePolicy with { Sha256DigestBase64 = hashOverride.Trim(), HashVerified = true };
    }
}

public sealed record TicketBaiSignRequest(
    string Province,
    string UnsignedTicketBaiXml,
    DateTime SigningTimeUtc,
    string? CertificatePath = null,
    string? CertificatePassword = null,
    string? CertificatePasswordEnvVar = null,
    string? PolicyHashOverride = null);

public sealed record TicketBaiSignatureResult(
    string ProviderId,
    string PolicyIdentifier,
    string PolicyHashBase64,
    bool PolicyHashVerified,
    string SignedXml,
    string SignatureValueBase64,
    string DigestValueBase64,
    bool IsSimulated);

/// <summary>
/// Pluggable XAdES-EPES XML signer for Basque Country TicketBAI (Araba, Bizkaia/BATUZ, Gipuzkoa).
/// Live production requires a qualified digital certificate issued by an accredited CA (Izenpe, FNMT, Camerfirma)
/// and a registered LicenciaTBAI from the competent Diputación Foral.
/// </summary>
public interface ITicketBaiSigner
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsSimulated { get; }
    TicketBaiSignatureResult SignInvoiceXml(TicketBaiSignRequest request);
}

/// <summary>
/// Deterministic dry-run simulator signer for TicketBAI XAdES-EPES when no X.509 certificate is configured.
/// Clearly marked SIMULATED-DRY-RUN and never claims a qualified Izenpe/FNMT certificate.
/// </summary>
public sealed class DryRunTicketBaiSimulatorSigner : ITicketBaiSigner
{
    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run TicketBAI XAdES-EPES Simulator (non-qualified)";
    public bool IsSimulated => true;

    public TicketBaiSignatureResult SignInvoiceXml(TicketBaiSignRequest request)
    {
        var policy = TicketBaiSignaturePolicies.Resolve(request.Province, request.PolicyHashOverride);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(request.UnsignedTicketBaiXml));
        var sigInput = Encoding.UTF8.GetBytes($"SIM-XADES-EPES|{request.Province}|{policy.IdentifierUri}|{Convert.ToBase64String(digest)}");
        var sigHash = SHA512.HashData(sigInput);
        var sigB64 = Convert.ToBase64String(sigHash);
        var digestB64 = Convert.ToBase64String(digest);

        var doc = XDocument.Parse(request.UnsignedTicketBaiXml);
        XNamespace ds = "http://www.w3.org/2000/09/xmldsig#";
        XNamespace xades = "http://uri.etsi.org/01903/v1.3.2#";
        doc.Root!.Add(new XElement(ds + "Signature",
            new XAttribute("Id", "SIMULATED-DRY-RUN"),
            new XElement(ds + "SignedInfo",
                new XElement(ds + "CanonicalizationMethod", new XAttribute("Algorithm", SignedXml.XmlDsigExcC14NTransformUrl)),
                new XElement(ds + "SignatureMethod", new XAttribute("Algorithm", SignedXml.XmlDsigRSASHA256Url)),
                new XElement(ds + "Reference",
                    new XAttribute("URI", ""),
                    new XElement(ds + "DigestMethod", new XAttribute("Algorithm", SignedXml.XmlDsigSHA256Url)),
                    new XElement(ds + "DigestValue", digestB64))),
            new XElement(ds + "SignatureValue", sigB64),
            new XElement(ds + "Object",
                new XElement(xades + "QualifyingProperties",
                    new XAttribute("Target", "#SIMULATED-DRY-RUN"),
                    new XElement(xades + "SignedProperties",
                        new XElement(xades + "SignedSignatureProperties",
                            new XElement(xades + "SigningTime", request.SigningTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)),
                            new XElement(xades + "SignaturePolicyIdentifier",
                                new XElement(xades + "SignaturePolicyId",
                                    new XElement(xades + "SigPolicyId",
                                        new XElement(xades + "Identifier", policy.IdentifierUri)),
                                    new XElement(xades + "SigPolicyHash",
                                        new XElement(ds + "DigestMethod", new XAttribute("Algorithm", SignedXml.XmlDsigSHA256Url)),
                                        new XElement(ds + "DigestValue", policy.Sha256DigestBase64))))))))));

        return new TicketBaiSignatureResult(
            ProviderId: ProviderId,
            PolicyIdentifier: policy.IdentifierUri,
            PolicyHashBase64: policy.Sha256DigestBase64,
            PolicyHashVerified: policy.HashVerified,
            SignedXml: doc.ToString(SaveOptions.DisableFormatting),
            SignatureValueBase64: sigB64,
            DigestValueBase64: digestB64,
            IsSimulated: true);
    }
}

/// <summary>
/// Real enveloped XAdES-EPES XML signer using System.Security.Cryptography.Xml (RSA-SHA256)
/// with SigningTime, SigningCertificateV2, and provincial TicketBAI SignaturePolicyIdentifier + SigPolicyHash.
/// Loads the hotel's X.509 PKCS#12 certificate from hotel configuration (or an injected X509Certificate2 in tests).
/// </summary>
public sealed class X509TicketBaiXadesSigner : ITicketBaiSigner
{
    public const string XadesNamespace = "http://uri.etsi.org/01903/v1.3.2#";
    public const string SignedPropertiesType = "http://uri.etsi.org/01903#SignedProperties";

    private readonly X509Certificate2? _injectedCertificate;

    public X509TicketBaiXadesSigner(X509Certificate2? certificate = null)
    {
        _injectedCertificate = certificate;
    }

    public string ProviderId => "x509-xades-epes";
    public string DisplayName => "X.509 Enveloped XAdES-EPES Signer (System.Security.Cryptography.Xml)";
    public bool IsSimulated => false;

    public TicketBaiSignatureResult SignInvoiceXml(TicketBaiSignRequest request)
    {
        var policy = TicketBaiSignaturePolicies.Resolve(request.Province, request.PolicyHashOverride);
        var ownsCert = _injectedCertificate is null;
        var cert = _injectedCertificate ?? LoadCertificate(request);
        try
        {
            using var rsa = cert.GetRSAPrivateKey()
                ?? throw new InvalidOperationException("TicketBAI XAdES-EPES signing requires an X.509 certificate with an RSA private key.");

            var xmlDoc = new XmlDocument { PreserveWhitespace = true };
            xmlDoc.LoadXml(request.UnsignedTicketBaiXml);

            var sigId = "Signature-" + Guid.NewGuid().ToString("N");
            var signedPropsId = "SignedProperties-" + Guid.NewGuid().ToString("N");

            var signedXml = new XadesSignedXml(xmlDoc)
            {
                SigningKey = rsa
            };
            signedXml.Signature.Id = sigId;
            signedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
            signedXml.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;

            // Reference 1: enveloped TicketBai root document
            var docRef = new Reference("") { DigestMethod = SignedXml.XmlDsigSHA256Url };
            docRef.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            docRef.AddTransform(new XmlDsigExcC14NTransform());
            signedXml.AddReference(docRef);

            // Build XAdES-EPES QualifyingProperties/SignedProperties
            var qualifyingProps = BuildQualifyingProperties(xmlDoc, sigId, signedPropsId, cert, request.SigningTimeUtc, policy);
            var dataObject = new DataObject { Data = qualifyingProps.SelectNodes(".")! };
            signedXml.AddObject(dataObject);

            // Reference 2: SignedProperties (must be signed per ETSI EN 319 132 / TicketBAI policy)
            var propsRef = new Reference("#" + signedPropsId)
            {
                Type = SignedPropertiesType,
                DigestMethod = SignedXml.XmlDsigSHA256Url
            };
            propsRef.AddTransform(new XmlDsigExcC14NTransform());
            signedXml.AddReference(propsRef);

            // KeyInfo with X509Certificate
            var keyInfo = new KeyInfo();
            keyInfo.AddClause(new KeyInfoX509Data(cert));
            signedXml.KeyInfo = keyInfo;

            signedXml.ComputeSignature();
            var sigElement = signedXml.GetXml();
            xmlDoc.DocumentElement!.AppendChild(xmlDoc.ImportNode(sigElement, true));

            var sigValueB64 = Convert.ToBase64String(signedXml.SignatureValue!);
            var docDigestB64 = Convert.ToBase64String(docRef.DigestValue!);

            return new TicketBaiSignatureResult(
                ProviderId: ProviderId,
                PolicyIdentifier: policy.IdentifierUri,
                PolicyHashBase64: policy.Sha256DigestBase64,
                PolicyHashVerified: policy.HashVerified,
                SignedXml: xmlDoc.OuterXml,
                SignatureValueBase64: sigValueB64,
                DigestValueBase64: docDigestB64,
                IsSimulated: false);
        }
        finally
        {
            if (ownsCert)
                cert.Dispose();
        }
    }

    public static bool VerifyEnvelopedXadesSignature(string signedXmlText, X509Certificate2? expectedCert = null)
    {
        var xmlDoc = new XmlDocument { PreserveWhitespace = true };
        xmlDoc.LoadXml(signedXmlText);

        var nsmgr = new XmlNamespaceManager(xmlDoc.NameTable);
        nsmgr.AddNamespace("ds", SignedXml.XmlDsigNamespaceUrl);
        var sigNode = xmlDoc.SelectSingleNode("//ds:Signature", nsmgr) as XmlElement;
        if (sigNode is null)
            return false;

        var signedXml = new XadesSignedXml(xmlDoc);
        signedXml.LoadXml(sigNode);

        if (expectedCert is not null)
            return signedXml.CheckSignature(expectedCert, verifySignatureOnly: true);

        // Extract embedded X509Certificate from KeyInfo
        foreach (KeyInfoClause clause in signedXml.KeyInfo)
        {
            if (clause is KeyInfoX509Data x509Data && x509Data.Certificates is { Count: > 0 } && x509Data.Certificates[0] is X509Certificate2 embeddedCert)
                return signedXml.CheckSignature(embeddedCert, verifySignatureOnly: true);
        }

        return signedXml.CheckSignature();
    }

    private static X509Certificate2 LoadCertificate(TicketBaiSignRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CertificatePath) || !File.Exists(request.CertificatePath))
            throw new InvalidOperationException($"TicketBAI PKCS#12 certificate file not found: '{request.CertificatePath}'.");

        var password = request.CertificatePassword;
        if (string.IsNullOrEmpty(password) && !string.IsNullOrWhiteSpace(request.CertificatePasswordEnvVar))
            password = Environment.GetEnvironmentVariable(request.CertificatePasswordEnvVar.Trim());

        return X509CertificateLoader.LoadPkcs12FromFile(request.CertificatePath, password);
    }

    private static XmlElement BuildQualifyingProperties(
        XmlDocument doc,
        string signatureId,
        string signedPropertiesId,
        X509Certificate2 cert,
        DateTime signingTimeUtc,
        TicketBaiPolicyInfo policy)
    {
        var qp = doc.CreateElement("xades", "QualifyingProperties", XadesNamespace);
        qp.SetAttribute("Target", "#" + signatureId);

        var sp = doc.CreateElement("xades", "SignedProperties", XadesNamespace);
        sp.SetAttribute("Id", signedPropertiesId);
        sp.SetAttribute("xmlns:xades", XadesNamespace);
        sp.SetAttribute("xmlns:ds", SignedXml.XmlDsigNamespaceUrl);
        qp.AppendChild(sp);

        var ssp = doc.CreateElement("xades", "SignedSignatureProperties", XadesNamespace);
        sp.AppendChild(ssp);

        var st = doc.CreateElement("xades", "SigningTime", XadesNamespace);
        st.InnerText = signingTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        ssp.AppendChild(st);

        // SigningCertificateV2 (SHA-256 cert digest + IssuerSerialV2)
        var scv2 = doc.CreateElement("xades", "SigningCertificateV2", XadesNamespace);
        var certEl = doc.CreateElement("xades", "Cert", XadesNamespace);
        var certDigest = doc.CreateElement("xades", "CertDigest", XadesNamespace);
        var certDm = doc.CreateElement("ds", "DigestMethod", SignedXml.XmlDsigNamespaceUrl);
        certDm.SetAttribute("Algorithm", SignedXml.XmlDsigSHA256Url);
        var certDv = doc.CreateElement("ds", "DigestValue", SignedXml.XmlDsigNamespaceUrl);
        certDv.InnerText = Convert.ToBase64String(SHA256.HashData(cert.RawData));
        certDigest.AppendChild(certDm);
        certDigest.AppendChild(certDv);
        certEl.AppendChild(certDigest);

        var issuerSerial = doc.CreateElement("xades", "IssuerSerialV2", XadesNamespace);
        issuerSerial.InnerText = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{cert.Issuer}|{cert.SerialNumber}"));
        certEl.AppendChild(issuerSerial);
        scv2.AppendChild(certEl);
        ssp.AppendChild(scv2);

        // SignaturePolicyIdentifier (XAdES-EPES)
        var spi = doc.CreateElement("xades", "SignaturePolicyIdentifier", XadesNamespace);
        var spIdWrap = doc.CreateElement("xades", "SignaturePolicyId", XadesNamespace);
        var sigPolId = doc.CreateElement("xades", "SigPolicyId", XadesNamespace);
        var identifier = doc.CreateElement("xades", "Identifier", XadesNamespace);
        identifier.InnerText = policy.IdentifierUri;
        sigPolId.AppendChild(identifier);
        spIdWrap.AppendChild(sigPolId);

        var sigPolHash = doc.CreateElement("xades", "SigPolicyHash", XadesNamespace);
        var polDm = doc.CreateElement("ds", "DigestMethod", SignedXml.XmlDsigNamespaceUrl);
        polDm.SetAttribute("Algorithm", SignedXml.XmlDsigSHA256Url);
        var polDv = doc.CreateElement("ds", "DigestValue", SignedXml.XmlDsigNamespaceUrl);
        polDv.InnerText = policy.Sha256DigestBase64;
        sigPolHash.AppendChild(polDm);
        sigPolHash.AppendChild(polDv);
        spIdWrap.AppendChild(sigPolHash);

        spi.AppendChild(spIdWrap);
        ssp.AppendChild(spi);

        return qp;
    }

    /// <summary>
    /// Custom SignedXml subclass that resolves Id attributes inside embedded DataObject elements
    /// (such as xades:SignedProperties) during both signing and verification.
    /// </summary>
    private sealed class XadesSignedXml(XmlDocument document) : SignedXml(document)
    {
        public override XmlElement? GetIdElement(XmlDocument? document, string idValue)
        {
            var standard = base.GetIdElement(document, idValue);
            if (standard is not null)
                return standard;

            if (Signature?.ObjectList is not null)
            {
                foreach (DataObject obj in Signature.ObjectList)
                {
                    if (obj.Data is null) continue;
                    foreach (XmlNode node in obj.Data)
                    {
                        var found = FindById(node, idValue);
                        if (found is not null)
                            return found;
                    }
                }
            }

            return document is not null ? FindById(document.DocumentElement, idValue) : null;
        }

        private static XmlElement? FindById(XmlNode? root, string idValue)
        {
            if (root is null) return null;
            if (root is XmlElement el && string.Equals(el.GetAttribute("Id"), idValue, StringComparison.Ordinal))
                return el;
            foreach (XmlNode child in root.ChildNodes)
            {
                var found = FindById(child, idValue);
                if (found is not null) return found;
            }
            return null;
        }
    }
}

/// <summary>
/// Generates Basque Country TicketBAI v1.2 XML invoice records (alternative to national AEAT VeriFactu)
/// for Araba/Álava, Bizkaia (with BATUZ LROE metadata), and Gipuzkoa.
/// Includes invoice chaining (EncadenamientoFacturaAnterior), real enveloped XAdES-EPES signature via
/// ITicketBaiSigner ("x509-xades-epes" with hotel X.509 certificate, or "simulator-dry-run"),
/// TBAI identifier with CRC-8, and province-specific QR validation URL.
/// VAT rate is resolved from the dated runtime ES VAT table (es-vat); never hardcoded.
/// </summary>
public static class TicketBaiFormatter
{
    public const string Format = "es-ticketbai-v1.2-xml";
    public const string OfficialSpecUrl = "https://www.batuz.eus/fitxategiak/batuz/ticketbai/Especificaciones_firma_v_act-en.pdf";

    public static readonly IReadOnlyDictionary<string, ITicketBaiSigner> Signers =
        new Dictionary<string, ITicketBaiSigner>(StringComparer.OrdinalIgnoreCase)
        {
            ["simulator-dry-run"] = new DryRunTicketBaiSimulatorSigner(),
            ["x509-xades-epes"] = new X509TicketBaiXadesSigner()
        };

    public static ITicketBaiSigner ResolveSigner(string? providerId)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? "simulator-dry-run" : providerId.Trim();
        return Signers.TryGetValue(id, out var signer)
            ? signer
            : throw new InvalidOperationException($"Unknown TicketBAI signer provider '{id}'.");
    }

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Spain?.TicketBai;
        var cfgErr = SpainComplianceRegistration.ValidateTicketBai(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TicketBaiObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.TicketBai", cfgErr));
        }

        if (context.Configuration.Compliance?.Spain?.VeriFactu?.Enabled == true)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TicketBaiObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.VeriFactu",
                "TicketBAI and VeriFactu are mutually exclusive; disable VeriFactu for Basque Country hotels."));
        }

        var providerId = string.IsNullOrWhiteSpace(settings?.SignerProvider) ? "simulator-dry-run" : settings!.SignerProvider!.Trim();
        if (!Signers.ContainsKey(providerId))
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TicketBaiObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.TicketBai.SignerProvider",
                $"Unknown TicketBAI signer provider '{providerId}'."));
        }
        else if (string.Equals(providerId, "x509-xades-epes", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(settings?.CertificatePath) || !File.Exists(settings.CertificatePath))
            {
                missing.Add(new ComplianceMissingItem(
                    SpainComplianceRegistration.TicketBaiObligationId,
                    "hotel", "system", "Hotel configuration", "Compliance.Spain.TicketBai.CertificatePath",
                    "XAdES-EPES signer requires a valid PKCS#12 CertificatePath (.pfx/.p12) on disk."));
            }
        }

        if (context.VatRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TicketBaiObligationId,
                "hotel", "system", "Runtime VAT rate table", "ComplianceSeedRates/ES.json#es-vat",
                "Missing dated runtime Spanish VAT rate table ('es-vat'). Configure or import via /api/compliance/ES/rates."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.VatRateTable, context.PeriodTo, "accommodation") is null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TicketBaiObligationId,
                "hotel", "system", "Runtime VAT rate table", "es-vat/accommodation",
                $"No effective Spanish VAT rate on {context.PeriodTo:yyyy-MM-dd} for category 'accommodation'."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context, ITicketBaiSigner? signerOverride = null)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.TicketBai!;
        var province = settings.Province!.Trim().ToLowerInvariant();
        var signer = signerOverride ?? ResolveSigner(settings.SignerProvider);
        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, "accommodation")!;
        var vatRate = resolvedVat.Amount;

        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        XNamespace t = "urn:ticketbai:emision";
        XNamespace ds = "http://www.w3.org/2000/09/xmldsig#";

        var batchItems = new List<XElement>();
        string? prevNumber = null;
        DateOnly? prevDate = null;
        string? prevSigPrefix = null;
        var qrUrls = new List<string>();
        decimal totalGross = 0m;
        bool policyHashVerified = true;

        foreach (var inv in periodInvoices)
        {
            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            var net = inv.NetTotal > 0m ? inv.NetTotal : Math.Round(gross / (1m + (vatRate / 100m)), 2, MidpointRounding.AwayFromZero);
            var vat = inv.TaxTotal > 0m ? inv.TaxTotal : gross - net;
            totalGross += gross;

            var issueDateStr = inv.IssueDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
            var encadenamiento = prevNumber is null
                ? null
                : new XElement("EncadenamientoFacturaAnterior",
                    new XElement("NumFacturaAnterior", prevNumber),
                    new XElement("FechaExpedicionFacturaAnterior", prevDate!.Value.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)),
                    new XElement("SignatureValueFirmaFacturaAnterior", prevSigPrefix!));

            var invoiceCore = new XElement(t + "TicketBai",
                new XAttribute(XNamespace.Xmlns + "T", t.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "ds", ds.NamespaceName),
                new XElement("Cabecera",
                    new XElement("IDVersionTBAI", "1.2")),
                new XElement("Sujetos",
                    new XElement("Emisor",
                        new XElement("NIF", settings.IssuerNif!.Trim().ToUpperInvariant()),
                        new XElement("ApellidosNombreRazonSocial", settings.IssuerName!.Trim()))),
                new XElement("Factura",
                    new XElement("CabeceraFactura",
                        new XElement("NumFactura", inv.DocumentNumber),
                        new XElement("FechaExpedicionFactura", issueDateStr),
                        new XElement("HoraExpedicionFactura", "12:00:00")),
                    new XElement("DatosFactura",
                        new XElement("DescripcionFactura", "Alojamiento hotelero"),
                        new XElement("ImporteTotalFactura", gross.ToString("F2", CultureInfo.InvariantCulture)),
                        new XElement("Claves",
                            new XElement("IDClave", new XElement("ClaveRegimenIvaOpTrascendencia", "01")))),
                    new XElement("TipoDesglose",
                        new XElement("DesgloseFactura",
                            new XElement("Sujeta",
                                new XElement("NoExenta",
                                    new XElement("DetalleNoExenta",
                                        new XElement("TipoNoExenta", "S1"),
                                        new XElement("DesgloseIVA",
                                            new XElement("DetalleIVA",
                                                new XElement("BaseImponible", net.ToString("F2", CultureInfo.InvariantCulture)),
                                                new XElement("TipoImpositivo", vatRate.ToString("F2", CultureInfo.InvariantCulture)),
                                                new XElement("CuotaImpuesto", vat.ToString("F2", CultureInfo.InvariantCulture)))))))))),
                new XElement("HuellaTBAI",
                    encadenamiento,
                    new XElement("Software",
                        new XElement("LicenciaTBAI", settings.LicenseTbai!.Trim()),
                        new XElement("EntidadDesarrolladora",
                            new XElement("NIF", settings.DeveloperNif!.Trim().ToUpperInvariant())),
                        new XElement("Nombre", string.IsNullOrWhiteSpace(settings.SoftwareName) ? "HotelDruid" : settings.SoftwareName.Trim()),
                        new XElement("Version", string.IsNullOrWhiteSpace(settings.SoftwareVersion) ? "1.0" : settings.SoftwareVersion.Trim()))));

            var sig = signer.SignInvoiceXml(new TicketBaiSignRequest(
                Province: province,
                UnsignedTicketBaiXml: invoiceCore.ToString(SaveOptions.DisableFormatting),
                SigningTimeUtc: context.UtcNow,
                CertificatePath: settings.CertificatePath,
                CertificatePassword: settings.CertificatePassword,
                CertificatePasswordEnvVar: settings.CertificatePasswordEnvVar,
                PolicyHashOverride: settings.PolicyHashOverride));

            policyHashVerified = sig.PolicyHashVerified;
            var sigPrefix13 = sig.SignatureValueBase64.Length >= 13
                ? sig.SignatureValueBase64[..13]
                : sig.SignatureValueBase64.PadRight(13, 'A');
            var tbaiBase = $"TBAI-{settings.IssuerNif!.Trim().ToUpperInvariant()}-{inv.IssueDate:ddMMyy}-{sigPrefix13}-";
            var crc3 = ComputeCrc8Decimal3(tbaiBase);
            var tbaiId = tbaiBase + crc3;
            var qrUrl = BuildQrUrl(province, tbaiId, inv.DocumentNumber, gross);
            qrUrls.Add(qrUrl);

            var signedInvoiceElement = XElement.Parse(sig.SignedXml, LoadOptions.PreserveWhitespace);

            batchItems.Add(new XElement("TicketBaiEntry",
                new XAttribute("documentId", inv.DocumentId),
                new XAttribute("tbaiId", tbaiId),
                new XAttribute("qrUrl", qrUrl),
                signedInvoiceElement));

            prevNumber = inv.DocumentNumber;
            prevDate = inv.IssueDate;
            prevSigPrefix = sigPrefix13;
        }

        var root = new XElement("TicketBaiBatch",
            new XAttribute("version", "1.2"),
            new XAttribute("province", province),
            new XAttribute("batuzLroe", province == "bizkaia" && settings.BatuzLroeEnabled ? "true" : "false"),
            new XAttribute("simulatedSigner", signer.IsSimulated ? "true" : "false"),
            new XAttribute("dryRun", "true"),
            batchItems);

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString(SaveOptions.DisableFormatting);
        var docId = $"es-ticketbai-{province}-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: SpainComplianceRegistration.CountryCode,
            ObligationId: SpainComplianceRegistration.TicketBaiObligationId,
            Format: Format,
            FileName: $"ticketbai-{province}-{context.PeriodFrom:yyyy-MM-dd}.xml",
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: periodInvoices.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["province"] = province,
                ["batuzLroeEnabled"] = province == "bizkaia" && settings.BatuzLroeEnabled,
                ["signerProvider"] = signer.ProviderId,
                ["signerSimulated"] = signer.IsSimulated,
                ["policyHashVerified"] = policyHashVerified,
                ["issuerNif"] = settings.IssuerNif!.Trim().ToUpperInvariant(),
                ["licenseTbai"] = settings.LicenseTbai!.Trim(),
                ["invoiceCount"] = periodInvoices.Count,
                ["grossTotal"] = totalGross,
                ["vatRatePercent"] = vatRate,
                ["sampleQrUrl"] = qrUrls.FirstOrDefault(),
                ["transmissionMode"] = "dry-run"
            });
    }

    public static string BuildQrUrl(string province, string tbaiId, string invoiceNumber, decimal grossTotal)
    {
        var baseUrl = province.ToLowerInvariant() switch
        {
            "araba" => "https://ticketbai.araba.eus/tbai/qrtbai/",
            "bizkaia" => "https://batuz.eus/QRTBAI/",
            "gipuzkoa" => "https://tbai.egoitza.gipuzkoa.eus/qr/",
            _ => "https://batuz.eus/QRTBAI/"
        };
        var qs = $"id={Uri.EscapeDataString(tbaiId)}&nf={Uri.EscapeDataString(invoiceNumber)}&i={grossTotal.ToString("F2", CultureInfo.InvariantCulture)}";
        var fullWithoutCr = $"{baseUrl}?{qs}";
        var cr = ComputeCrc8Decimal3(fullWithoutCr);
        return $"{fullWithoutCr}&cr={cr}";
    }

    /// <summary>Standard TicketBAI CRC-8 (polynomial 0x07, formatted as 3 zero-padded decimal digits).</summary>
    public static string ComputeCrc8Decimal3(string value)
    {
        byte crc = 0;
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
        }
        return crc.ToString("000", CultureInfo.InvariantCulture);
    }
}
