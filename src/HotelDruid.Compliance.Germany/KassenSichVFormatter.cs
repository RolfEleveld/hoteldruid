using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    string PaymentType,
    string? StateDirectory = null);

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
/// Dry-run simulator for KassenSichV TSE signing with a strictly monotonic per-TSE signature counter
/// persisted in file-based storage (&lt;stateDirectory&gt;/de-tse-counters/&lt;tseSerial&gt;.counter.json).
/// Clearly tagged SIMULATED-DRY-RUN and never claims BSI TR-03153 certification.
/// </summary>
public sealed class DryRunGermanyTseSimulator : IGermanyTseProvider
{
    private static readonly object CounterGate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string? _defaultStateDirectory;
    private readonly Dictionary<string, long> _memoryCounters = new(StringComparer.OrdinalIgnoreCase);

    public DryRunGermanyTseSimulator(string? defaultStateDirectory = null)
    {
        _defaultStateDirectory = string.IsNullOrWhiteSpace(defaultStateDirectory) ? null : defaultStateDirectory;
    }

    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run KassenSichV TSE Simulator (non-certified)";
    public bool IsSimulated => true;

    public GermanyTseSignature SignTransaction(GermanyTseTransactionRequest request)
    {
        var startIso = request.StartedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var logIso = request.FinishedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var counter = NextMonotonicCounter(request.TseSerialNumber, request.StateDirectory ?? _defaultStateDirectory);
        var raw = $"{request.ClientId}|{request.TseSerialNumber}|{request.TransactionNumber}|{counter}|{startIso}|{logIso}|{request.GrossAmount.ToString("F2", CultureInfo.InvariantCulture)}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var sigB64 = Convert.ToBase64String(hash);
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

    private long NextMonotonicCounter(string tseSerialNumber, string? stateDirectory)
    {
        var key = tseSerialNumber.Trim();
        lock (CounterGate)
        {
            if (string.IsNullOrWhiteSpace(stateDirectory))
            {
                var nextMem = _memoryCounters.TryGetValue(key, out var curMem) ? curMem + 1L : 1L;
                _memoryCounters[key] = nextMem;
                return nextMem;
            }

            var countersDir = Path.Combine(stateDirectory, "de-tse-counters");
            Directory.CreateDirectory(countersDir);
            var safeName = SanitizeFileName(key);
            var path = Path.Combine(countersDir, safeName + ".counter.json");

            long current = 0;
            if (File.Exists(path))
            {
                try
                {
                    var state = JsonSerializer.Deserialize<TseCounterState>(File.ReadAllText(path));
                    if (state is not null && state.SignatureCounter > 0)
                        current = state.SignatureCounter;
                }
                catch
                {
                    current = 0;
                }
            }

            var next = current + 1L;
            var updated = new TseCounterState(key, next, DateTime.UtcNow);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(updated, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
            return next;
        }
    }

    private static string SanitizeFileName(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return sb.Length == 0 ? "tse" : sb.ToString();
    }

    private sealed record TseCounterState(string TseSerialNumber, long SignatureCounter, DateTime UpdatedAtUtc);
}

/// <summary>
/// Generates German KassenSichV (§ 146a AO) artifacts:
/// 1) DSFinV-K v2.3 official ZIP archive containing GDPdU index.xml (per gdpdu-01-09-2004.dtd),
///    gdpdu-01-09-2004.dtd, and 13 official BZSt CSV tables (cashpointclosing, location, cashregister,
///    tse, vat, businesscases, payment, transactions, transactions_tse, transactions_vat, datapayment,
///    lines, lines_vat) + Belegausgabepflicht QR receipt payloads signed via IGermanyTseProvider.
/// 2) ELSTER § 146a Abs. 4 AO Kassenmeldung XML (mandatory since 1 Jan 2025; new systems within 1 month).
/// VAT rates are read from the dated runtime DE VAT table (de-vat); never hardcoded.
/// </summary>
public static class KassenSichVFormatter
{
    public const string DsfinvkFormat = "de-dsfinvk-2.3-zip";
    public const string ElsterFormat = "de-elster-kassenmeldung-146a-xml";
    public const string OfficialSpecUrl = "https://www.bzst.de/DE/Unternehmen/Aussenpruefungen/DigitaleSchnittstelleFinV/digitaleschnittstellefinv.html";
    public const string ElsterSpecUrl = "https://www.elster.de/eportal/formulare-leistungen/alleformulare/mitteilung146a";

    private static readonly CultureInfo DeCulture = CultureInfo.GetCultureInfo("de-DE");
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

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

        if (settings is null || !settings.Enabled)
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV",
                "German KassenSichV (TSE / DSFinV-K) obligation is disabled."));
            return new ComplianceValidationResult(false, missing);
        }

        if (string.IsNullOrWhiteSpace(context.HotelName))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Settings.HotelName",
                "HotelName is required for DSFinV-K (cashpointclosing.csv / location.csv) and ELSTER § 146a Abs. 4 AO registration."));
        }

        if (string.IsNullOrWhiteSpace(settings.ClientId))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.ClientId",
                "KassenSichV requires ClientId (Kassen-ID)."));
        }

        if (string.IsNullOrWhiteSpace(settings.CashRegisterSerialNumber))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.CashRegisterSerialNumber",
                "KassenSichV requires CashRegisterSerialNumber (KASSE_SERIENNR)."));
        }

        if (string.IsNullOrWhiteSpace(settings.CashRegisterBrand))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.CashRegisterBrand",
                "KassenSichV requires CashRegisterBrand (Hersteller / KASSE_BRAND)."));
        }

        if (string.IsNullOrWhiteSpace(settings.CashRegisterModel))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.CashRegisterModel",
                "KassenSichV requires CashRegisterModel (Modell / KASSE_MODELL)."));
        }

        if (string.IsNullOrWhiteSpace(settings.TaxNumber))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.TaxNumber",
                "KassenSichV requires TaxNumber (Steuernummer) for DSFinV-K and ELSTER § 146a Abs. 4 AO."));
        }

        if (string.IsNullOrWhiteSpace(settings.TseSerialNumber))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.TseSerialNumber",
                "KassenSichV requires TseSerialNumber (Seriennummer TSE)."));
        }

        var providerId = string.IsNullOrWhiteSpace(settings.TseProvider) ? "simulator-dry-run" : settings.TseProvider.Trim();
        IGermanyTseProvider? resolvedProvider = null;
        if (!Providers.TryGetValue(providerId, out resolvedProvider))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.TseProvider",
                $"Unknown KassenSichV TSE provider '{providerId}'."));
        }
        else if (!resolvedProvider.IsSimulated && string.IsNullOrWhiteSpace(settings.TseCertificateId))
        {
            missing.Add(new ComplianceMissingItem(
                obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.TseCertificateId",
                "Live TSE provider requires TseCertificateId (BSI Zertifizierungs-ID)."));
        }

        if (obligationId == GermanyComplianceRegistration.KassenSichVDsfinvkObligationId)
        {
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
            if (!settings.ElsterRegistrationEnabled)
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.ElsterRegistrationEnabled",
                    "ELSTER Kassenmeldung (§ 146a Abs. 4 AO) is disabled in KassenSichV settings."));
            }
            if (string.IsNullOrWhiteSpace(settings.AcquisitionDate) || !DateOnly.TryParse(settings.AcquisitionDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId, "hotel", "system", "Hotel configuration", "Compliance.Germany.KassenSichV.AcquisitionDate",
                    "ELSTER Kassenmeldung requires a valid AcquisitionDate (yyyy-MM-dd)."));
            }
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument GenerateDsfinvk(ComplianceGenerationContext context, IGermanyTseProvider? providerOverride = null)
    {
        var validation = Validate(GermanyComplianceRegistration.KassenSichVDsfinvkObligationId, context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Germany!.KassenSichV!;
        var provider = providerOverride ?? ResolveProvider(settings.TseProvider);
        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, "accommodation")!;
        var vatRate = resolvedVat.Amount;
        var ustKey = vatRate == 19m ? "1" : vatRate == 7m ? "2" : "5";

        var clientId = settings.ClientId!.Trim();
        var hotelName = context.HotelName!.Trim();
        var brand = settings.CashRegisterBrand!.Trim();
        var model = settings.CashRegisterModel!.Trim();
        var serial = settings.CashRegisterSerialNumber!.Trim();
        var taxNo = settings.TaxNumber!.Trim();
        var vatId = settings.VatId?.Trim() ?? "";
        var tseSerial = settings.TseSerialNumber!.Trim();
        var tseCertId = settings.TseCertificateId?.Trim() ?? "";
        var currency = string.IsNullOrWhiteSpace(context.Configuration.DefaultCurrency)
            ? "EUR"
            : context.Configuration.DefaultCurrency.Trim().ToUpperInvariant();

        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        var zErstellung = context.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var zNr = context.PeriodTo.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var zBuchungstag = context.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        static string Csv(string? value)
        {
            var s = value ?? "";
            if (s.IndexOfAny([';', '"', '\r', '\n']) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
        static string Dec(decimal d) => d.ToString("0.00", DeCulture);
        static string DecQty(decimal d) => d.ToString("0.000", DeCulture);
        static string Row(params string?[] fields) => string.Join(';', fields.Select(Csv));
        static void AppendHeader(StringBuilder sb, string fileName) => sb.Append(string.Join(';', DsfinvkSchema.TableColumns[fileName])).Append("\r\n");
        static void AppendRow(StringBuilder sb, params string?[] fields) => sb.Append(Row(fields)).Append("\r\n");

        var transactionsCsv = new StringBuilder();
        var transactionsTseCsv = new StringBuilder();
        var transactionsVatCsv = new StringBuilder();
        var datapaymentCsv = new StringBuilder();
        var linesCsv = new StringBuilder();
        var linesVatCsv = new StringBuilder();

        AppendHeader(transactionsCsv, "transactions.csv");
        AppendHeader(transactionsTseCsv, "transactions_tse.csv");
        AppendHeader(transactionsVatCsv, "transactions_vat.csv");
        AppendHeader(datapaymentCsv, "datapayment.csv");
        AppendHeader(linesCsv, "lines.csv");
        AppendHeader(linesVatCsv, "lines_vat.csv");

        var qrPayloads = new List<string>();
        var idx = 0;
        decimal grandGross = 0m;
        decimal grandNet = 0m;
        decimal grandVat = 0m;
        string firstBonId = "";
        string lastBonId = "";

        foreach (var inv in periodInvoices)
        {
            idx++;
            if (idx == 1) firstBonId = inv.DocumentId;
            lastBonId = inv.DocumentId;

            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            var net = inv.NetTotal > 0m ? inv.NetTotal : Math.Round(gross / (1m + (vatRate / 100m)), 2, MidpointRounding.AwayFromZero);
            var vat = inv.TaxTotal > 0m ? inv.TaxTotal : gross - net;
            grandGross += gross;
            grandNet += net;
            grandVat += vat;

            var started = inv.IssueDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
            var finished = started.AddSeconds(5);
            var sig = provider.SignTransaction(new GermanyTseTransactionRequest(
                ClientId: clientId,
                TseSerialNumber: tseSerial,
                TransactionNumber: idx.ToString(CultureInfo.InvariantCulture),
                StartedUtc: started,
                FinishedUtc: finished,
                GrossAmount: gross,
                VatAmount: vat,
                VatRatePercent: vatRate,
                PaymentType: "Unbar",
                StateDirectory: context.StateRoot));

            qrPayloads.Add(sig.QrReceiptPayload);

            // transactions.csv (23 cols)
            AppendRow(transactionsCsv,
                clientId, zErstellung, zNr, inv.DocumentId, inv.DocumentNumber, "Beleg", "Beherbergung",
                clientId, "0", sig.StartTimeIso, sig.LogTimeIso, "SYSTEM", "SYSTEM", Dec(gross),
                "", "", "", "", "", "", "", "", "");

            // transactions_tse.csv (13 cols)
            AppendRow(transactionsTseCsv,
                clientId, zErstellung, zNr, inv.DocumentId, "1", idx.ToString(CultureInfo.InvariantCulture),
                sig.StartTimeIso, sig.LogTimeIso, "Kassenbeleg-V1",
                sig.SignatureCounter.ToString(CultureInfo.InvariantCulture), sig.SignatureBase64, "", "");

            // transactions_vat.csv (8 cols)
            AppendRow(transactionsVatCsv,
                clientId, zErstellung, zNr, inv.DocumentId, ustKey, Dec(gross), Dec(net), Dec(vat));

            // datapayment.csv (9 cols)
            AppendRow(datapaymentCsv,
                clientId, zErstellung, zNr, inv.DocumentId, "Unbar", "Unbar", currency, Dec(gross), Dec(gross));

            // lines.csv (21 cols)
            AppendRow(linesCsv,
                clientId, zErstellung, zNr, inv.DocumentId, "1", "", "Beherbergung",
                clientId, "Umsatz", "Beherbergung", "1", "0", "", "1", "", "1", "Beherbergung",
                DecQty(1m), DecQty(1m), "Nacht", Dec(gross));

            // lines_vat.csv (9 cols)
            AppendRow(linesVatCsv,
                clientId, zErstellung, zNr, inv.DocumentId, "1", ustKey, Dec(gross), Dec(net), Dec(vat));
        }

        // Master & closing tables
        var cashpointclosingCsv = new StringBuilder();
        AppendHeader(cashpointclosingCsv, "cashpointclosing.csv");
        // 16 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;Z_BUCHUNGSTAG;TAXONOMIE_VERSION;Z_START_ID;Z_ENDE_ID;NAME;STRASSE;PLZ;ORT;LAND;STNR;USTID;Z_SE_ZAHLUNGEN;Z_SE_BARZAHLUNGEN
        AppendRow(cashpointclosingCsv,
            clientId, zErstellung, zNr, zBuchungstag, "2.3", firstBonId, lastBonId,
            hotelName, "", "", "", "DEU", taxNo, vatId, Dec(grandGross), Dec(0m));

        var locationCsv = new StringBuilder();
        AppendHeader(locationCsv, "location.csv");
        // 9 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;LOC_NAME;LOC_STRASSE;LOC_PLZ;LOC_ORT;LOC_LAND;LOC_USTID
        AppendRow(locationCsv,
            clientId, zErstellung, zNr, hotelName, "", "", "", "DEU", vatId);

        var cashregisterCsv = new StringBuilder();
        AppendHeader(cashregisterCsv, "cashregister.csv");
        // 10 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;KASSE_BRAND;KASSE_MODELL;KASSE_SERIENNR;KASSE_SW_BRAND;KASSE_SW_VERSION;KASSE_BASISWAEH_CODE;KEINE_UST_ZUORDNUNG
        AppendRow(cashregisterCsv,
            clientId, zErstellung, zNr, brand, model, serial, "HotelDruid", "1.0", currency, "0");

        var tseCsv = new StringBuilder();
        AppendHeader(tseCsv, "tse.csv");
        // 11 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;TSE_ID;TSE_SERIAL;TSE_SIG_ALGO;TSE_ZEITFORMAT;TSE_PD_ENCODING;TSE_PUBLIC_KEY;TSE_ZERTIFIKAT_I;TSE_ZERTIFIKAT_II
        AppendRow(tseCsv,
            clientId, zErstellung, zNr, "1", tseSerial, "ecdsa-plain-SHA256", "unixTime", "UTF-8",
            "", tseCertId, "");

        var vatCsv = new StringBuilder();
        AppendHeader(vatCsv, "vat.csv");
        // 6 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;UST_SCHLUESSEL;UST_SATZ;UST_BESCHR
        AppendRow(vatCsv,
            clientId, zErstellung, zNr, ustKey, Dec(vatRate), resolvedVat.Label);

        var businesscasesCsv = new StringBuilder();
        AppendHeader(businesscasesCsv, "businesscases.csv");
        // 10 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;GV_TYP;GV_NAME;AGENTUR_ID;UST_SCHLUESSEL;Z_UMS_BRUTTO;Z_UMS_NETTO;Z_UST
        AppendRow(businesscasesCsv,
            clientId, zErstellung, zNr, "Umsatz", "Beherbergung", "", ustKey, Dec(grandGross), Dec(grandNet), Dec(grandVat));

        var paymentCsv = new StringBuilder();
        AppendHeader(paymentCsv, "payment.csv");
        // 6 cols: Z_KASSE_ID;Z_ERSTELLUNG;Z_NR;ZAHLART_TYP;ZAHLART_NAME;Z_ZAHLART_BETRAG
        AppendRow(paymentCsv,
            clientId, zErstellung, zNr, "Unbar", "Unbar", Dec(grandGross));

        var indexXml = DsfinvkSchema.BuildIndexXml(hotelName, "");
        var dtdText = DsfinvkSchema.LoadGdpduDtd();

        var archiveFiles = new (string Name, string Content)[]
        {
            ("index.xml", indexXml),
            (DsfinvkSchema.DtdFileName, dtdText),
            ("cashpointclosing.csv", cashpointclosingCsv.ToString()),
            ("location.csv", locationCsv.ToString()),
            ("cashregister.csv", cashregisterCsv.ToString()),
            ("tse.csv", tseCsv.ToString()),
            ("vat.csv", vatCsv.ToString()),
            ("businesscases.csv", businesscasesCsv.ToString()),
            ("payment.csv", paymentCsv.ToString()),
            ("transactions.csv", transactionsCsv.ToString()),
            ("transactions_tse.csv", transactionsTseCsv.ToString()),
            ("transactions_vat.csv", transactionsVatCsv.ToString()),
            ("datapayment.csv", datapaymentCsv.ToString()),
            ("lines.csv", linesCsv.ToString()),
            ("lines_vat.csv", linesVatCsv.ToString())
        };

        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Utf8NoBom))
            {
                foreach (var (name, content) in archiveFiles)
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    var bytes = Utf8NoBom.GetBytes(content);
                    entryStream.Write(bytes, 0, bytes.Length);
                }
            }
            zipBytes = ms.ToArray();
        }

        var docId = $"de-dsfinvk-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: GermanyComplianceRegistration.CountryCode,
            ObligationId: GermanyComplianceRegistration.KassenSichVDsfinvkObligationId,
            Format: DsfinvkFormat,
            FileName: $"dsfinvk-{context.PeriodFrom:yyyy-MM-dd}.zip",
            ContentType: "application/zip",
            Content: indexXml,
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
                ["clientId"] = clientId,
                ["tseSerialNumber"] = tseSerial,
                ["transactionCount"] = periodInvoices.Count,
                ["grossTotal"] = grandGross,
                ["vatRatePercent"] = vatRate,
                ["tableCount"] = 13,
                ["zipBytes"] = zipBytes.Length,
                ["sampleQrPayload"] = qrPayloads.FirstOrDefault(),
                ["transmissionMode"] = "dry-run"
            },
            BinaryContent: zipBytes);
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
                    new XElement("Name", context.HotelName!.Trim()),
                    new XElement("Steuernummer", settings.TaxNumber!.Trim()),
                    string.IsNullOrWhiteSpace(settings.VatId) ? null : new XElement("UStIdNr", settings.VatId.Trim())),
                new XElement("Meldungsart", actionType),
                new XElement("ElektronischesAufzeichnungssystem",
                    new XElement("KassenId", settings.ClientId!.Trim()),
                    new XElement("Art", "Elektronische oder computergestützte Kassensysteme oder Registrierkassen"),
                    new XElement("Hersteller", settings.CashRegisterBrand!.Trim()),
                    new XElement("Modell", settings.CashRegisterModel!.Trim()),
                    new XElement("Seriennummer", settings.CashRegisterSerialNumber!.Trim()),
                    new XElement("Anschaffungsdatum", settings.AcquisitionDate!.Trim()),
                    string.IsNullOrWhiteSpace(settings.DecommissioningDate)
                        ? null
                        : new XElement("Ausserbetriebnahmedatum", settings.DecommissioningDate.Trim())),
                new XElement("TechnischeSicherheitseinrichtung",
                    new XElement("SeriennummerTSE", settings.TseSerialNumber!.Trim()),
                    string.IsNullOrWhiteSpace(settings.TseCertificateId)
                        ? null
                        : new XElement("ZertifizierungsId", settings.TseCertificateId.Trim()),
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
