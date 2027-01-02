using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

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
    TicketBaiSignatureResult SignInvoiceXml(string province, string canonicalPayload);
}

public sealed record TicketBaiSignatureResult(
    string ProviderId,
    string PolicyIdentifier,
    string SignatureValueBase64,
    string DigestValueBase64,
    bool IsSimulated);

/// <summary>
/// Deterministic dry-run simulator signer for TicketBAI XAdES-EPES.
/// Clearly marked SIMULATED-DRY-RUN and never claims a qualified Izenpe/FNMT certificate.
/// </summary>
public sealed class DryRunTicketBaiSimulatorSigner : ITicketBaiSigner
{
    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run TicketBAI XAdES-EPES Simulator (non-qualified)";
    public bool IsSimulated => true;

    public TicketBaiSignatureResult SignInvoiceXml(string province, string canonicalPayload)
    {
        var policy = province.ToLowerInvariant() switch
        {
            "araba" => "https://ticketbai.araba.eus/tbai/sinadura/",
            "bizkaia" => "https://www.batuz.eus/fitxategiak/batuz/ticketbai/sinadura_elektronikoaren_zehaztapenak_especificaciones_de_la_firma_electronica_v1_0.pdf",
            "gipuzkoa" => "https://www.gipuzkoa.eus/ticketbai/sinadura",
            _ => "https://www.batuz.eus/fitxategiak/batuz/ticketbai/"
        };
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPayload));
        var sigInput = Encoding.UTF8.GetBytes($"SIM-XADES-EPES|{province}|{policy}|{Convert.ToBase64String(digest)}");
        var sigHash = SHA512.HashData(sigInput);
        return new TicketBaiSignatureResult(
            ProviderId: ProviderId,
            PolicyIdentifier: policy,
            SignatureValueBase64: Convert.ToBase64String(sigHash),
            DigestValueBase64: Convert.ToBase64String(digest),
            IsSimulated: true);
    }
}

/// <summary>
/// Generates Basque Country TicketBAI v1.2 XML invoice records (alternative to national AEAT VeriFactu)
/// for Araba/Álava, Bizkaia (with BATUZ LROE metadata), and Gipuzkoa.
/// Includes invoice chaining (EncadenamientoFacturaAnterior), XAdES-EPES signature element via ITicketBaiSigner,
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
            ["simulator-dry-run"] = new DryRunTicketBaiSimulatorSigner()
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

        var providerId = settings?.SignerProvider ?? "simulator-dry-run";
        if (!Signers.ContainsKey(providerId))
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TicketBaiObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.TicketBai.SignerProvider",
                $"Unknown TicketBAI signer provider '{providerId}'."));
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

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.TicketBai!;
        var province = settings.Province!.Trim().ToLowerInvariant();
        var signer = ResolveSigner(settings.SignerProvider);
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
                        new XElement("Nombre", settings.SoftwareName ?? "HotelDruid"),
                        new XElement("Version", settings.SoftwareVersion ?? "1.0"))));

            var sig = signer.SignInvoiceXml(province, invoiceCore.ToString(SaveOptions.DisableFormatting));
            var sigPrefix13 = sig.SignatureValueBase64.Length >= 13 ? sig.SignatureValueBase64[..13] : sig.SignatureValueBase64.PadRight(13, 'A');
            var tbaiBase = $"TBAI-{settings.IssuerNif!.Trim().ToUpperInvariant()}-{inv.IssueDate:ddMMyy}-{sigPrefix13}-";
            var crc3 = ComputeCrc8Decimal3(tbaiBase);
            var tbaiId = tbaiBase + crc3;
            var qrUrl = BuildQrUrl(province, tbaiId, inv.DocumentNumber, gross);
            qrUrls.Add(qrUrl);

            invoiceCore.Add(
                new XElement(ds + "Signature",
                    new XAttribute("Id", $"Signature-{inv.DocumentId}"),
                    new XAttribute("Simulated", sig.IsSimulated ? "true" : "false"),
                    new XElement(ds + "SignedInfo",
                        new XElement(ds + "SignatureMethod", new XAttribute("Algorithm", "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256")),
                        new XElement(ds + "Reference",
                            new XElement(ds + "DigestValue", sig.DigestValueBase64))),
                    new XElement(ds + "SignatureValue", sig.SignatureValueBase64),
                    new XElement("XAdESPolicyIdentifier", sig.PolicyIdentifier)),
                new XElement("TicketBaiIdentifier", tbaiId),
                new XElement("QrValidationUrl", qrUrl));

            batchItems.Add(invoiceCore);

            prevNumber = inv.DocumentNumber;
            prevDate = inv.IssueDate;
            prevSigPrefix = sig.SignatureValueBase64.Length > 100 ? sig.SignatureValueBase64[..100] : sig.SignatureValueBase64;
        }

        var envelope = new XElement("TicketBaiBatch",
            new XAttribute("province", province),
            new XAttribute("batuzLroe", province == "bizkaia" && settings.BatuzLroeEnabled ? "true" : "false"),
            new XAttribute("dryRun", "true"),
            new XAttribute("simulatedSignature", signer.IsSimulated ? "true" : "false"),
            batchItems);

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), envelope);
        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString();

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
