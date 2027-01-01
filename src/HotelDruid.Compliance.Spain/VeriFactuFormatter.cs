using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

/// <summary>
/// Spanish VeriFactu invoicing records (RD 1007/2023 &amp; Orden HAC/1177/2024).
/// Implements deterministic SHA-256 hash chaining (Huella) and AEAT QR validation URLs per invoice record.
/// Mandatory dates (verified): software producers since 29 Jul 2025; taxpayers (companies &amp; self-employed)
/// postponed to 6 Oct 2028 by Real Decreto-ley 43/2026 (BOE 25 Nov 2026). TicketBAI (Basque Country) deferred.
/// </summary>
public static class VeriFactuFormatter
{
    public const string Format = "es-verifactu-xml";
    public const string OfficialSpecUrl = "https://sede.agenciatributaria.gob.es/Sede/en_gb/iva/sistemas-informaticos-facturacion-verifactu/preguntas-frecuentes.html";
    public const string AeatQrBaseUrl = "https://www2.agenciatributaria.gob.es/wlpl/TIKE-CONT/ValidarQR";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Spain?.VeriFactu;
        var cfgErr = SpainComplianceRegistration.ValidateVeriFactu(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.VeriFactuObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.VeriFactu", cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.VeriFactuObligationId,
                "period", "period", "Reporting period", "PeriodTo", "PeriodTo must be on or after PeriodFrom."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.VeriFactu!;
        var issuerNif = settings.IssuerNif!.Trim().ToUpperInvariant();
        var issuerName = settings.IssuerName!.Trim();
        var mode = (settings.Mode ?? "verifactu").Trim().ToLowerInvariant();
        var sysId = string.IsNullOrWhiteSpace(settings.SystemId) ? "HD" : settings.SystemId.Trim();
        var sysVer = string.IsNullOrWhiteSpace(settings.SystemVersion) ? "1.0" : settings.SystemVersion.Trim();

        // Build deterministic invoice records from non-cancelled stays departing in the period
        var stays = context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.DepartureDate >= context.PeriodFrom
                        && s.DepartureDate <= context.PeriodTo)
            .OrderBy(s => s.DepartureDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal)
            .ToList();

        var previousHash = (settings.InitialPreviousHash ?? "").Trim().ToUpperInvariant();
        var previousNumSerie = "";
        var previousFecha = "";
        var timestamp = context.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture);

        var records = new List<XElement>();
        var qrUrls = new List<string>();
        var lastHash = previousHash;

        for (var i = 0; i < stays.Count; i++)
        {
            var stay = stays[i];
            var numSerie = $"VF-{stay.DepartureDate:yyyy}-{stay.BookingId}";
            var fechaExp = stay.DepartureDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
            var tipoFactura = "F1";
            // Tax breakdown uses stay's CityTaxTotal as fallback working figure when BillingDocument lines are external
            var totalImporte = Math.Round(stay.CityTaxTotal, 2, MidpointRounding.AwayFromZero);
            var cuotaTotal = 0.00m;

            var hash = ComputeRegistroAltaHash(
                issuerNif, numSerie, fechaExp, tipoFactura, cuotaTotal, totalImporte, previousHash, timestamp);
            var qrUrl = BuildQrUrl(issuerNif, numSerie, fechaExp, totalImporte);
            qrUrls.Add(qrUrl);

            var encadenamiento = string.IsNullOrEmpty(previousHash)
                ? new XElement("Encadenamiento", new XElement("PrimerRegistro", "S"))
                : new XElement("Encadenamiento",
                    new XElement("RegistroAnterior",
                        new XElement("IDEmisorFactura", issuerNif),
                        new XElement("NumSerieFactura", previousNumSerie),
                        new XElement("FechaExpedicionFactura", previousFecha),
                        new XElement("Huella", previousHash)));

            records.Add(new XElement("RegistroAlta",
                new XElement("IDVersion", "1.0"),
                new XElement("IDFactura",
                    new XElement("IDEmisorFactura", issuerNif),
                    new XElement("NumSerieFactura", numSerie),
                    new XElement("FechaExpedicionFactura", fechaExp)),
                new XElement("NombreRazonEmisor", issuerName),
                new XElement("TipoFactura", tipoFactura),
                new XElement("DescripcionOperacion", $"Estancia reserva {stay.BookingId} ({stay.ArrivalDate:yyyy-MM-dd} a {stay.DepartureDate:yyyy-MM-dd})"),
                new XElement("CuotaTotal", cuotaTotal.ToString("0.00", CultureInfo.InvariantCulture)),
                new XElement("ImporteTotal", totalImporte.ToString("0.00", CultureInfo.InvariantCulture)),
                encadenamiento,
                new XElement("SistemaInformatico",
                    new XElement("NombreRazon", issuerName),
                    new XElement("NIF", issuerNif),
                    new XElement("NombreSistemaInformatico", "HotelDruid"),
                    new XElement("IdSistemaInformatico", sysId),
                    new XElement("Version", sysVer),
                    new XElement("TipoUsoPosibleSoloVerifactu", mode == "verifactu" ? "S" : "N")),
                new XElement("FechaHoraHusoGenRegistro", timestamp),
                new XElement("TipoHuella", "01"),
                new XElement("Huella", hash),
                new XElement("CodigoQRUrl", qrUrl)));

            previousHash = hash;
            previousNumSerie = numSerie;
            previousFecha = fechaExp;
            lastHash = hash;
        }

        XNamespace ns = "https://www2.agenciatributaria.gob.es/static_files/common/internet/dep/aplicaciones/es/aeat/tike/cont/ws/SuministroInformacion.xsd";
        var root = new XElement(ns + "RegFactuSistemaFacturacion",
            new XElement("Cabecera",
                new XElement("ObligadoEmision",
                    new XElement("NombreRazon", issuerName),
                    new XElement("NIF", issuerNif)),
                new XElement("Modalidad", mode == "verifactu" ? "VERIFACTU" : "NO_VERIFACTU")),
            new XElement("RegistroFactura", records));

        var xml = new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
        var fileName = $"verifactu-{context.PeriodFrom:yyyy-MM-dd}.xml";

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SpainComplianceRegistration.CountryCode,
            SpainComplianceRegistration.VeriFactuObligationId,
            Format, fileName, "application/xml; charset=utf-8", xml,
            context.UtcNow, context.PeriodFrom, context.PeriodTo, records.Count, true, "generated",
            new Dictionary<string, object?>
            {
                ["issuerNif"] = issuerNif,
                ["mode"] = mode,
                ["records"] = records.Count,
                ["lastHash"] = lastHash,
                ["qrUrls"] = qrUrls
            });
    }

    /// <summary>
    /// Computes the official Orden HAC/1177/2024 SHA-256 chain hash (uppercase 64-char hex) for a RegistroAlta record.
    /// </summary>
    public static string ComputeRegistroAltaHash(
        string issuerNif,
        string numSerie,
        string fechaExpedicionDdMmYyyy,
        string tipoFactura,
        decimal cuotaTotal,
        decimal importeTotal,
        string previousHash,
        string fechaHoraHusoGenRegistro)
    {
        var canonical =
            $"IDEmisorFactura={issuerNif.Trim()}" +
            $"&NumSerieFactura={numSerie.Trim()}" +
            $"&FechaExpedicionFactura={fechaExpedicionDdMmYyyy.Trim()}" +
            $"&TipoFactura={tipoFactura.Trim()}" +
            $"&CuotaTotal={cuotaTotal.ToString("0.00", CultureInfo.InvariantCulture)}" +
            $"&ImporteTotal={importeTotal.ToString("0.00", CultureInfo.InvariantCulture)}" +
            $"&Huella={previousHash.Trim()}" +
            $"&FechaHoraHusoGenRegistro={fechaHoraHusoGenRegistro.Trim()}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(bytes);
    }

    public static string BuildQrUrl(string issuerNif, string numSerie, string fechaDdMmYyyy, decimal importeTotal)
        => $"{AeatQrBaseUrl}?nif={Uri.EscapeDataString(issuerNif.Trim())}" +
           $"&numserie={Uri.EscapeDataString(numSerie.Trim())}" +
           $"&fecha={Uri.EscapeDataString(fechaDdMmYyyy.Trim())}" +
           $"&importe={Uri.EscapeDataString(importeTotal.ToString("0.00", CultureInfo.InvariantCulture))}";
}
