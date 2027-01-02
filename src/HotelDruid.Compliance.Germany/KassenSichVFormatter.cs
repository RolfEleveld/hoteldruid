using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// Pluggable provider interface for a BSI-certified Technical Security Device (TSE, TR-03153 / TR-03151)
/// under German KassenSichV / § 146a AO. Live production requires either a certified local hardware TSE
/// (USB/SD/LAN) or a certified cloud TSE provider (e.g. fiskaly, Swissbit Cloud, Deutsche Fiskal).
/// </summary>
public interface IGermanyTseProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsSimulated { get; }
    GermanyTseSignature SignTransaction(GermanyTseTransactionRequest request);
}

public sealed record GermanyTseTransactionRequest(
    string ClientId,
    string TseSerialNumber,
    string TransactionNumber,
    DateTime StartedUtc,
    DateTime FinishedUtc,
    decimal GrossAmount,
    decimal VatAmount,
    decimal VatRatePercent,
    string PaymentType);

public sealed record GermanyTseSignature(
    string ProviderId,
    string TseSerialNumber,
    string CertificateId,
    long SignatureCounter,
    string StartTimeIso,
    string LogTimeIso,
    string SignatureBase64,
    string QrReceiptPayload,
    bool IsSimulated);

/// <summary>
/// Deterministic dry-run simulator for KassenSichV TSE signing.
/// Clearly tagged SIMULATED-DRY-RUN and never claims BSI TR-03153 certification.
/// </summary>
public sealed class DryRunGermanyTseSimulator : IGermanyTseProvider
{
    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run KassenSichV TSE Simulator (non-certified)";
    public bool IsSimulated => true;

    public GermanyTseSignature SignTransaction(GermanyTseTransactionRequest request)
    {
        var startIso = request.StartedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var logIso = request.FinishedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var raw = $"{request.ClientId}|{request.TseSerialNumber}|{request.TransactionNumber}|{startIso}|{logIso}|{request.GrossAmount.ToString("F2", CultureInfo.InvariantCulture)}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var sigB64 = Convert.ToBase64String(hash);
        var counter = Math.Abs(BitConverter.ToInt32(hash, 0) % 100000) + 1L;
        var qr = $"V0;{request.ClientId};Kassenbeleg-V1;{request.GrossAmount.ToString("F2", CultureInfo.InvariantCulture)}_{request.VatRatePercent.ToString("F2", CultureInfo.InvariantCulture)};{request.PaymentType}:{request.GrossAmount.ToString("F2", CultureInfo.InvariantCulture)};{request.TransactionNumber};{counter};{startIso};{logIso};ecdsa-plain-SHA256-SIMULATED;{request.TseSerialNumber};{sigB64}";

        return new GermanyTseSignature(
            ProviderId: ProviderId,
            TseSerialNumber: request.TseSerialNumber,
            CertificateId: "SIMULATOR-DRY-RUN-NOT-BSI-CERTIFIED",
            SignatureCounter: counter,
            StartTimeIso: startIso,
            LogTimeIso: logIso,
            SignatureBase64: sigB64,
            QrReceiptPayload: qr,
            IsSimulated: true);
    }
}

/// <summary>
/// Generates German KassenSichV (§ 146a AO) artifacts:
/// 1) DSFinV-K v2.3 structured XML export bundle (index + cashregister, tse, transactions, transactions_tse,
///    lines, datapayment tables + Belegausgabepflicht QR receipt payloads signed via IGermanyTseProvider).
/// 2) ELSTER § 146a Abs. 4 AO Kassenmeldung XML (mandatory since 1 Jan 2025; new systems within 1 month).
/// VAT rates are read from the dated runtime DE VAT table (de-vat); never hardcoded.
/// </summary>
public static class KassenSichVFormatter
{
    public const string DsfinvkFormat = "de-dsfinvk-2.3-xml";
    public const string ElsterFormat = "de-elster-kassenmeldung-146a-xml";
    public const string OfficialSpecUrl = "https://www.bzst.de/DE/Unternehmen/Aussenpruefungen/DigitaleSchnittstelleFinV/digitaleschnittstellefinv_node.html";
    public const string ElsterSpecUrl = "https://www.elster.de/eportal/formulare-leistungen/alleformulare/mitteilung146a";

    public static readonly IReadOnlyDictionary<string, IGermanyTseProvider> Providers =
        new Dictionary<string, IGermanyTseProvider>(StringComparer.OrdinalIgnoreCase)
        {
            ["simulator-dry-run"] = new DryRunGermanyTseSimulator()
        };

    public static IGermanyTseProvider ResolveProvider(string? providerId)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? "simulator-dry-run" : providerId.Trim();
        return Providers.TryGetValue(id, out var p)
            ? p
            : throw new InvalidOperationException($"Unknown KassenSichV TSE provider '{id}'.");
    }

    public static ComplianceValidationResult Validate(string obligationId, ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Germany?.KassenSichV;
        var cfgErr = GermanyComplianceRegistration.ValidateKassenSichV(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV", cfgErr));
        }

        if (obligationId == GermanyComplianceRegistration.KassenSichVDsfinvkObligationId)
        {
            var providerId = settings?.TseProvider ?? "simulator-dry-run";
            if (!Providers.ContainsKey(providerId))
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.TseProvider",
                    $"Unknown KassenSichV TSE provider '{providerId}'."));
            }

            if (context.VatRateTable is null)
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Runtime VAT rate table", "ComplianceSeedRates/DE.json#de-vat",
                    "Missing dated runtime German VAT rate table ('de-vat'). Configure or import via /api/compliance/DE/rates."));
            }
            else if (ComplianceTaxRateResolver.Resolve(context.VatRateTable, context.PeriodTo, "accommodation") is null)
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Runtime VAT rate table", "de-vat/accommodation",
                    $"No effective German VAT rate on {context.PeriodTo:yyyy-MM-dd} for category 'accommodation'."));
            }
        }
        else if (obligationId == GermanyComplianceRegistration.KassenSichVElsterObligationId)
        {
            if (settings?.ElsterRegistrationEnabled != true)
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.ElsterRegistrationEnabled",
                    "ELSTER Kassenmeldung (§ 146a Abs. 4 AO) is disabled in KassenSichV settings."));
            }
            if (string.IsNullOrWhiteSpace(settings?.AcquisitionDate) || !DateOnly.TryParse(settings.AcquisitionDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.AcquisitionDate",
                    "ELSTER Kassenmeldung requires a valid AcquisitionDate (yyyy-MM-dd)."));
            }
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument GenerateDsfinvk(ComplianceGenerationContext context)
    {
        var validation = Validate(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Germany!.KassenSichV!;
        var provider = ResolveProvider(settings.TseProvider);
        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, "accommodation")!;
        var vatRate = resolvedVat.Amount;

        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        var transactionsRows = new StringBuilder();
        transactionsRows.AppendLine("Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;BON_ID;BON_NR;BON_TYP;BON_NAME;TERMINAL_ID;BON_STORNO;BON_START;BON_ENDE;BEDIENER_ID;UMS_BRUTTO;KUNDE_NAME");
        var tseRows = new StringBuilder();
        tseRows.AppendLine("Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;BON_ID;TSE_ID;TSE_TANR;TSE_TA_START;TSE_TA_ENDE;TSE_TA_VORGANGSART;TSE_TA_SIGZ;TSE_TA_SIG;TSE_TA_FEHLER;TSE_VORGANGSDATEN");
        var linesRows = new StringBuilder();
        linesRows.AppendLine("Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;BON_ID;POS_ZEILE;GUTSCHEIN_NR;ARTIKELTEXT;POS_TERMINAL_ID;GV_TYP;GV_NAME;INHAUS;P_STORNO;AGENTUR_ID;ART_NR;GTIN;WARENGR_ID;WARENGR;MENGE;FAKTOR;EINHEIT;STK_BR;UST_SCHLUESSEL;UST_SATZ;NETTO;BRUTTO;UST");
        var receiptElements = new List<XElement>();

        var zErstellung = context.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var zNr = context.PeriodTo.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var idx = 0;
        decimal grandGross = 0m;

        foreach (var inv in periodInvoices)
        {
            idx++;
            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            var net = inv.NetTotal > 0m ? inv.NetTotal : Math.Round(gross / (1m + (vatRate / 100m)), 2, MidpointRounding.AwayFromZero);
            var vat = inv.TaxTotal > 0m ? inv.TaxTotal : gross - net;
            grandGross += gross;

            var started = inv.IssueDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
            var finished = started.AddSeconds(5);
            var sig = provider.SignTransaction(new GermanyTseTransactionRequest(
                ClientId: settings.ClientId!.Trim(),
                TseSerialNumber: settings.TseSerialNumber!.Trim(),
                TransactionNumber: idx.ToString(CultureInfo.InvariantCulture),
                StartedUtc: started,
                FinishedUtc: finished,
                GrossAmount: gross,
                VatAmount: vat,
                VatRatePercent: vatRate,
                PaymentType: "Unbar"));

            transactionsRows.AppendLine($"{settings.ClientId!.Trim()};{zErstellung};{zNr};{inv.DocumentId};{inv.DocumentNumber};Beleg;Beherbergung;{settings.ClientId!.Trim()};0;{sig.StartTimeIso};{sig.LogTimeIso};SYSTEM;{gross.ToString("F2", CultureInfo.InvariantCulture)};");
            tseRows.AppendLine($"{settings.ClientId!.Trim()};{zErstellung};{zNr};{inv.DocumentId};1;{idx};{sig.StartTimeIso};{sig.LogTimeIso};Kassenbeleg-V1;{sig.SignatureCounter};{sig.SignatureBase64};;");
            linesRows.AppendLine($"{settings.ClientId!.Trim()};{zErstellung};{zNr};{inv.DocumentId};1;;Beherbergung;{settings.ClientId!.Trim()};Umsatz;Beherbergung;1;0;;;;1;Beherbergung;1;1;Nacht;{gross.ToString("F2", CultureInfo.InvariantCulture)};2;{vatRate.ToString("F2", CultureInfo.InvariantCulture)};{net.ToString("F2", CultureInfo.InvariantCulture)};{gross.ToString("F2", CultureInfo.InvariantCulture)};{vat.ToString("F2", CultureInfo.InvariantCulture)}");

            receiptElements.Add(new XElement("Beleg",
                new XAttribute("bonId", inv.DocumentId),
                new XAttribute("bonNr", inv.DocumentNumber),
                new XElement("TseSerial", sig.TseSerialNumber),
                new XElement("SignatureCounter", sig.SignatureCounter),
                new XElement("StartTime", sig.StartTimeIso),
                new XElement("LogTime", sig.LogTimeIso),
                new XElement("Signature", sig.SignatureBase64),
                new XElement("QrPayload", sig.QrReceiptPayload)));
        }

        var cashRegisterCsv = $"Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;KASSE_BRAND;KASSE_MODELL;KASSE_SERIENNR;KASSE_SW_BRAND;KASSE_SW_VERSION;KASSE_BASISWAEH_CODE;KEINE_UST_ZUORDNUNG\n{settings.ClientId!.Trim()};{zErstellung};{zNr};{settings.CashRegisterBrand ?? "HotelDruid"};{settings.CashRegisterModel ?? "HotelDruid POS"};{settings.CashRegisterSerialNumber!.Trim()};HotelDruid;1.0;EUR;0\n";
        var tseCsv = $"Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;TSE_ID;TSE_SERIAL;TSE_SIG_ALGO;TSE_ZEITFORMAT;TSE_PD_ENCODING;TSE_PUBLIC_KEY;TSE_ZERTIFIKAT_I\n{settings.ClientId!.Trim()};{zErstellung};{zNr};1;{settings.TseSerialNumber!.Trim()};ecdsa-plain-SHA256;unixTime;UTF-8;{(provider.IsSimulated ? "SIMULATED-KEY" : "EXTERNAL-TSE")};{settings.TseCertificateId ?? "SIMULATOR-DRY-RUN"}\n";

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("DSFinVKExport",
                new XAttribute("version", "2.3"),
                new XAttribute("simulatedTse", provider.IsSimulated ? "true" : "false"),
                new XElement("Metadata",
                    new XElement("TaxNumber", settings.TaxNumber!.Trim()),
                    new XElement("ClientId", settings.ClientId!.Trim()),
                    new XElement("PeriodFrom", context.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("PeriodTo", context.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("VatRatePercent", vatRate.ToString("F2", CultureInfo.InvariantCulture)),
                    new XElement("ProviderId", provider.ProviderId)),
                new XElement("Files",
                    new XElement("File", new XAttribute("name", "cashregister.csv"), new XCData(cashRegisterCsv)),
                    new XElement("File", new XAttribute("name", "tse.csv"), new XCData(tseCsv)),
                    new XElement("File", new XAttribute("name", "transactions.csv"), new XCData(transactionsRows.ToString())),
                    new XElement("File", new XAttribute("name", "transactions_tse.csv"), new XCData(tseRows.ToString())),
                    new XElement("File", new XAttribute("name", "lines.csv"), new XCData(linesRows.ToString()))),
                new XElement("BelegausgabepflichtReceipts", receiptElements)));

        var xml = doc.Declaration + "\n" + doc.Root!.ToString();
        var docId = $"de-dsfinvk-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: GermanyComplianceRegistration.CountryCode,
            ObligationId: GermanyComplianceRegistration.KassenSichVDsfinvkObligationId,
            Format: DsfinvkFormat,
            FileName: $"dsfinvk-{context.PeriodFrom:yyyy-MM-dd}.xml",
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
                ["dsfinvkVersion"] = "2.3",
                ["providerId"] = provider.ProviderId,
                ["providerSimulated"] = provider.IsSimulated,
                ["clientId"] = settings.ClientId!.Trim(),
                ["tseSerialNumber"] = settings.TseSerialNumber!.Trim(),
                ["transactionCount"] = periodInvoices.Count,
                ["grossTotal"] = grandGross,
                ["vatRatePercent"] = vatRate,
                ["transmissionMode"] = "dry-run"
            });
    }

    public static ComplianceGeneratedDocument GenerateElsterRegistration(ComplianceGenerationContext context)
    {
        var validation = Validate(GermanyComplianceRegistration.KassenSichVElsterObligationId, context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Germany!.KassenSichV!;
        var actionType = string.IsNullOrWhiteSpace(settings.DecommissioningDate) ? "ANMELDUNG" : "ABMELDUNG";

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("Mitteilung146aAO",
                new XAttribute("version", "2025.1"),
                new XAttribute("dryRun", "true"),
                new XElement("Steuerpflichtiger",
                    new XElement("Name", context.HotelName ?? "Hotel"),
                    new XElement("Steuernummer", settings.TaxNumber!.Trim()),
                    string.IsNullOrWhiteSpace(settings.VatId) ? null : new XElement("UStIdNr", settings.VatId.Trim())),
                new XElement("Meldungsart", actionType),
                new XElement("ElektronischesAufzeichnungssystem",
                    new XElement("KassenId", settings.ClientId!.Trim()),
                    new XElement("Art", "Elektronische oder computergestützte Kassensysteme oder Registrierkassen"),
                    new XElement("Hersteller", settings.CashRegisterBrand ?? "HotelDruid"),
                    new XElement("Modell", settings.CashRegisterModel ?? "HotelDruid POS"),
                    new XElement("Seriennummer", settings.CashRegisterSerialNumber!.Trim()),
                    new XElement("Anschaffungsdatum", settings.AcquisitionDate!.Trim()),
                    string.IsNullOrWhiteSpace(settings.DecommissioningDate)
                        ? null
                        : new XElement("Ausserbetriebnahmedatum", settings.DecommissioningDate.Trim())),
                new XElement("TechnischeSicherheitseinrichtung",
                    new XElement("SeriennummerTSE", settings.TseSerialNumber!.Trim()),
                    new XElement("ZertifizierungsId", settings.TseCertificateId ?? "SIMULATOR-DRY-RUN"),
                    new XElement("SignaturAlgorithmus", "ecdsa-plain-SHA256"))));

        var xml = doc.Declaration + "\n" + doc.Root!.ToString();
        var docId = $"de-elster-146a-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: GermanyComplianceRegistration.CountryCode,
            ObligationId: GermanyComplianceRegistration.KassenSichVElsterObligationId,
            Format: ElsterFormat,
            FileName: $"elster-kassenmeldung-{context.PeriodTo:yyyy-MM-dd}.xml",
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: 1,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["actionType"] = actionType,
                ["taxNumber"] = settings.TaxNumber!.Trim(),
                ["clientId"] = settings.ClientId!.Trim(),
                ["tseSerialNumber"] = settings.TseSerialNumber!.Trim(),
                ["acquisitionDate"] = settings.AcquisitionDate!.Trim(),
                ["transmissionMode"] = "dry-run"
            });
    }
}
