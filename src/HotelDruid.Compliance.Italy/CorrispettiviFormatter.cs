using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Pluggable provider interface for Italian Corrispettivi Telematici (D.Lgs. 127/2015 Art. 2).
/// Live legal transmission requires either a certified Registratore Telematico (RT) hardware/server-RT
/// device registered on Agenzia delle Entrate Fatture e Corrispettivi, or manual entry via the
/// Agenzia delle Entrate "Documento Commerciale Online" portal.
/// </summary>
public interface ICorrispettiviProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsSimulated { get; }
    CorrispettiviClosureReceipt SignDailyClosure(CorrispettiviClosureRequest request);
}

public sealed record CorrispettiviClosureRequest(
    string VatNumber,
    string DeviceId,
    string ProcedureMode,
    DateOnly ClosureDate,
    int DocumentCount,
    decimal NetAmount,
    decimal VatAmount,
    decimal VatRatePercent,
    decimal GrossAmount,
    string PayloadXml);

public sealed record CorrispettiviClosureReceipt(
    string ProviderId,
    string TransmissionId,
    string SealSha256,
    bool IsSimulated,
    string Note);

/// <summary>
/// Dry-run / simulator provider for Corrispettivi Telematici. Produces deterministic SHA-256 seals
/// tagged SIMULATED-DRY-RUN and never claims Agenzia delle Entrate RT certification.
/// </summary>
public sealed class DryRunCorrispettiviSimulator : ICorrispettiviProvider
{
    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run Corrispettivi Simulator (non-certified)";
    public bool IsSimulated => true;

    public CorrispettiviClosureReceipt SignDailyClosure(CorrispettiviClosureRequest request)
    {
        var input = $"{request.VatNumber}|{request.DeviceId}|{request.ClosureDate:yyyy-MM-dd}|{request.DocumentCount}|{request.GrossAmount.ToString("F2", CultureInfo.InvariantCulture)}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
        return new CorrispettiviClosureReceipt(
            ProviderId: ProviderId,
            TransmissionId: $"SIM-COR10-{request.ClosureDate:yyyyMMdd}-{hash[..12]}",
            SealSha256: hash,
            IsSimulated: true,
            Note: "Simulated dry-run closure only. Live B2C receipts require a certified Registratore Telematico (RT) or Agenzia delle Entrate Documento Commerciale Online.");
    }
}

/// <summary>
/// Generates Agenzia delle Entrate Corrispettivi Telematici XML (Allegato Tipi Dati per i Corrispettivi v7.0,
/// Formato COR10) for daily hotel B2C receipts when guests do not request a FatturaPA e-invoice.
/// VAT rate is resolved from the dated runtime IT VAT rate table (it-vat); never hardcoded.
/// </summary>
public static class CorrispettiviFormatter
{
    public const string Format = "it-corrispettivi-xml-v7";
    public const string OfficialSpecUrl = "https://www.agenziaentrate.gov.it/portale/web/guest/schede/comunicazioni/fatture-e-corrispettivi/fatture-e-corrispettivi-st";

    public static readonly IReadOnlyDictionary<string, ICorrispettiviProvider> Providers =
        new Dictionary<string, ICorrispettiviProvider>(StringComparer.OrdinalIgnoreCase)
        {
            ["simulator-dry-run"] = new DryRunCorrispettiviSimulator()
        };

    public static ICorrispettiviProvider ResolveProvider(string? providerId)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? "simulator-dry-run" : providerId.Trim();
        return Providers.TryGetValue(id, out var provider)
            ? provider
            : throw new InvalidOperationException($"Unknown Corrispettivi provider '{id}'. Registered providers: {string.Join(", ", Providers.Keys)}.");
    }

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Italy?.Corrispettivi;
        var cfgErr = ItalyComplianceRegistration.ValidateCorrispettivi(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.CorrispettiviObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Italy.Corrispettivi", cfgErr));
        }

        var providerId = settings?.Provider ?? "simulator-dry-run";
        if (!Providers.ContainsKey(providerId))
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.CorrispettiviObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Italy.Corrispettivi.Provider",
                $"Unknown Corrispettivi provider '{providerId}'."));
        }

        var vatCategory = string.IsNullOrWhiteSpace(settings?.VatCategoryCode) ? "accommodation" : settings!.VatCategoryCode!.Trim();
        if (context.VatRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.CorrispettiviObligationId,
                "hotel", "system", "Runtime VAT rate table", "ComplianceSeedRates/IT.json#it-vat",
                "Missing dated runtime Italian VAT rate table ('it-vat'). Configure or import it via /api/compliance/IT/rates."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.VatRateTable, context.PeriodTo, vatCategory) is null)
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.CorrispettiviObligationId,
                "hotel", "system", "Runtime VAT rate table", $"it-vat/{vatCategory}",
                $"No effective Italian VAT rate on {context.PeriodTo:yyyy-MM-dd} for category '{vatCategory}'."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Italy!.Corrispettivi!;
        var mode = (settings.ProcedureMode ?? "rt").Trim().ToLowerInvariant();
        var provider = ResolveProvider(settings.Provider);
        var vatCategory = string.IsNullOrWhiteSpace(settings.VatCategoryCode) ? "accommodation" : settings.VatCategoryCode!.Trim();
        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, vatCategory)!;
        var vatRate = resolvedVat.Amount;

        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        decimal totalGross = 0m;
        decimal totalNet = 0m;
        decimal totalVat = 0m;
        foreach (var inv in periodInvoices)
        {
            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            var net = inv.NetTotal > 0m ? inv.NetTotal : Math.Round(gross / (1m + (vatRate / 100m)), 2, MidpointRounding.AwayFromZero);
            var vat = inv.TaxTotal > 0m ? inv.TaxTotal : gross - net;
            totalGross += gross;
            totalNet += net;
            totalVat += vat;
        }

        XNamespace ns = "http://ivaservizi.agenziaentrate.gov.it/docs/xsd/corrispettivi/dati/v1.0";
        var deviceId = settings.DeviceId?.Trim() ?? "";
        // CorrispettiviTypes_v1.0.xsd Integer15Type: positive integer 1..999999999999999
        var progressive = $"{context.PeriodTo:yyyyMMdd}01";

        // Per CorrispettiviTypes_v1.0.xsd:
        // - simulazione attribute has fixed="true" (must be omitted when not simulated)
        // - Dispositivo is optional (minOccurs="0"); Tipo accepts only "MC" (Multi-cassa) or "DA" (Vending)
        // - Totali sequence order: NumeroDocCommerciali, PagatoContanti, PagatoElettronico
        var dispositivoEl = !string.IsNullOrWhiteSpace(deviceId)
            ? new XElement("Dispositivo",
                new XElement("Tipo", "MC"),
                new XElement("IdDispositivo", deviceId))
            : null;

        var rootEl = new XElement(ns + "DatiCorrispettivi",
            new XAttribute("versione", "COR10"),
            provider.IsSimulated ? new XAttribute("simulazione", "true") : null,
            new XElement("Trasmissione",
                new XElement("Progressivo", progressive),
                new XElement("Formato", "COR10"),
                dispositivoEl),
            new XElement("DataOraRilevazione", context.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)),
            new XElement("DatiRT",
                new XElement("Riepilogo",
                    new XElement("IVA",
                        new XElement("AliquotaIVA", vatRate.ToString("F2", CultureInfo.InvariantCulture)),
                        new XElement("Imposta", totalVat.ToString("F2", CultureInfo.InvariantCulture))),
                    new XElement("Ammontare", totalNet.ToString("F2", CultureInfo.InvariantCulture)),
                    new XElement("ImportoParziale", totalGross.ToString("F2", CultureInfo.InvariantCulture))),
                new XElement("Totali",
                    new XElement("NumeroDocCommerciali", periodInvoices.Count),
                    new XElement("PagatoContanti", "0.00"),
                    new XElement("PagatoElettronico", totalGross.ToString("F2", CultureInfo.InvariantCulture)))));

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), rootEl);
        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString();

        var receipt = provider.SignDailyClosure(new CorrispettiviClosureRequest(
            VatNumber: settings.VatNumber!.Trim(),
            DeviceId: deviceId,
            ProcedureMode: mode,
            ClosureDate: context.PeriodTo,
            DocumentCount: periodInvoices.Count,
            NetAmount: totalNet,
            VatAmount: totalVat,
            VatRatePercent: vatRate,
            GrossAmount: totalGross,
            PayloadXml: xml));

        var docId = $"it-corrispettivi-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: ItalyComplianceRegistration.CountryCode,
            ObligationId: ItalyComplianceRegistration.CorrispettiviObligationId,
            Format: Format,
            FileName: $"corrispettivi-{context.PeriodTo:yyyy-MM-dd}.xml",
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
                ["procedureMode"] = mode,
                ["providerId"] = receipt.ProviderId,
                ["providerSimulated"] = receipt.IsSimulated,
                ["transmissionId"] = receipt.TransmissionId,
                ["sealSha256"] = receipt.SealSha256,
                ["vatNumber"] = settings.VatNumber!.Trim(),
                ["deviceId"] = deviceId,
                ["vatRatePercent"] = vatRate,
                ["vatRateStatus"] = context.VatRateTable!.Status,
                ["documentCount"] = periodInvoices.Count,
                ["netTotal"] = totalNet,
                ["vatTotal"] = totalVat,
                ["grossTotal"] = totalGross,
                ["transmissionMode"] = "dry-run"
            });
    }
}
