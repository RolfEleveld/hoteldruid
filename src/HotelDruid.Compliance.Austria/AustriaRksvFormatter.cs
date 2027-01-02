using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

/// <summary>
/// Pluggable provider interface for an Austrian RKSV Signaturerstellungseinheit (§ 131b BAO, RKSV).
/// Live production requires a certified signature creation unit (e.g. A-Trust, PrimeSign, GlobalTrust)
/// and registration of the cash register and signature unit in FinanzOnline.
/// </summary>
public interface IAustriaRksvSigner
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsSimulated { get; }
    AustriaRksvReceiptSignature SignReceipt(AustriaRksvReceiptRequest request);
}

public sealed record AustriaRksvReceiptRequest(
    string CashRegisterId,
    string ReceiptNumber,
    DateTime ReceiptTimestampUtc,
    decimal AmountNormal20,
    decimal AmountReduced10,
    decimal AmountReduced13,
    decimal AmountZero,
    decimal AmountSpecial,
    decimal CumulativeTurnover,
    string CertificateSerialNumber,
    string PreviousReceiptChainValue);

public sealed record AustriaRksvReceiptSignature(
    string ProviderId,
    string MachineReadableQrCode,
    string JwsCompact,
    string NextChainValue,
    bool IsSimulated);

/// <summary>
/// Deterministic dry-run simulator for Austrian RKSV JWS receipt signing.
/// Clearly tagged SIMULATED-DRY-RUN and never claims A-Trust/PrimeSign certification.
/// </summary>
public sealed class DryRunAustriaRksvSimulator : IAustriaRksvSigner
{
    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run RKSV Signaturerstellungseinheit Simulator (non-certified)";
    public bool IsSimulated => true;

    public AustriaRksvReceiptSignature SignReceipt(AustriaRksvReceiptRequest request)
    {
        var ts = request.ReceiptTimestampUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var encTurnover = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"SIM-AES|{request.CashRegisterId}|{request.CumulativeTurnover.ToString("F2", CultureInfo.InvariantCulture)}"))[..8]);
        var payload = $"_R1-AT1_{request.CashRegisterId}_{request.ReceiptNumber}_{ts}_{Fmt(request.AmountNormal20)}_{Fmt(request.AmountReduced10)}_{Fmt(request.AmountReduced13)}_{Fmt(request.AmountZero)}_{Fmt(request.AmountSpecial)}_{encTurnover}_{request.CertificateSerialNumber}_{request.PreviousReceiptChainValue}";
        var headerB64 = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"ES256-SIMULATED\"}"));
        var payloadB64 = Base64Url(Encoding.UTF8.GetBytes(payload));
        var sigBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{headerB64}.{payloadB64}"));
        var sigB64Url = Base64Url(sigBytes);
        var jws = $"{headerB64}.{payloadB64}.{sigB64Url}";
        var qr = $"{payload}_{Convert.ToBase64String(sigBytes)}";
        var nextChain = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(jws))[..8]);

        return new AustriaRksvReceiptSignature(ProviderId, qr, jws, nextChain, IsSimulated: true);
    }

    private static string Fmt(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    private static string Base64Url(byte[] data)
        => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Generates Austrian RKSV Datenerfassungsprotokoll (DEP) JSON export with chained JWS signatures,
/// Beleg-QR payloads, and FinanzOnline registration metadata.
/// VAT rate is resolved from dated runtime table AT.json#at-vat; never hardcoded.
/// </summary>
public static class AustriaRksvFormatter
{
    public const string Format = "at-rksv-dep-json";
    public const string OfficialSpecUrl = "https://www.ris.bka.gv.at/GeltendeFassung.wxe?Abfrage=Bundesnormen&Gesetzesnummer=20009390";

    public static readonly IReadOnlyDictionary<string, IAustriaRksvSigner> Signers =
        new Dictionary<string, IAustriaRksvSigner>(StringComparer.OrdinalIgnoreCase)
        {
            ["simulator-dry-run"] = new DryRunAustriaRksvSimulator()
        };

    public static IAustriaRksvSigner ResolveSigner(string? providerId)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? "simulator-dry-run" : providerId.Trim();
        return Signers.TryGetValue(id, out var s)
            ? s
            : throw new InvalidOperationException($"Unknown RKSV signature provider '{id}'.");
    }

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Austria?.Rksv;
        var cfgErr = AustriaComplianceRegistration.ValidateRksv(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.RksvObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.Rksv", cfgErr));
        }

        var providerId = settings?.SignatureProvider ?? "simulator-dry-run";
        if (!Signers.TryGetValue(providerId, out var signer))
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.RksvObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.Rksv.SignatureProvider",
                $"Unknown RKSV signature provider '{providerId}'."));
        }
        else if (!signer.IsSimulated && string.IsNullOrWhiteSpace(settings?.AesKeyId))
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.RksvObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.Rksv.AesKeyId",
                "Live RKSV signature provider requires AesKeyId."));
        }

        if (context.VatRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.RksvObligationId,
                "hotel", "system", "Runtime VAT rate table", "ComplianceSeedRates/AT.json#at-vat",
                "Missing dated runtime Austrian VAT rate table ('at-vat')."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.VatRateTable, context.PeriodTo, "accommodation") is null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.RksvObligationId,
                "hotel", "system", "Runtime VAT rate table", "at-vat/accommodation",
                $"No effective Austrian VAT rate on {context.PeriodTo:yyyy-MM-dd} for category 'accommodation'."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Austria!.Rksv!;
        var signer = ResolveSigner(settings.SignatureProvider);
        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, "accommodation")!;
        var vatRate = resolvedVat.Amount;

        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        var chain = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(settings.CashRegisterId!.Trim()))[..8]);
        decimal cumulative = 0m;
        var belege = new List<string>();
        var qrCodes = new List<object>();

        foreach (var inv in periodInvoices)
        {
            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            cumulative += gross;
            var ts = inv.IssueDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
            var sig = signer.SignReceipt(new AustriaRksvReceiptRequest(
                CashRegisterId: settings.CashRegisterId!.Trim(),
                ReceiptNumber: inv.DocumentNumber,
                ReceiptTimestampUtc: ts,
                AmountNormal20: 0m,
                AmountReduced10: gross,
                AmountReduced13: 0m,
                AmountZero: 0m,
                AmountSpecial: 0m,
                CumulativeTurnover: cumulative,
                CertificateSerialNumber: settings.CertificateSerialNumber!.Trim(),
                PreviousReceiptChainValue: chain));
            belege.Add(sig.JwsCompact);
            qrCodes.Add(new { receiptNumber = inv.DocumentNumber, qrCode = sig.MachineReadableQrCode });
            chain = sig.NextChainValue;
        }

        var depExport = new
        {
            BelegeGruppe = new[]
            {
                new
                {
                    Signaturzertifikat = settings.CertificateSerialNumber!.Trim(),
                    Zertifizierungsstellen = new[] { signer.IsSimulated ? "SIMULATOR-DRY-RUN-NOT-CERTIFIED" : "EXTERNAL-PROVIDER" },
                    BelegeKompakt = belege
                }
            },
            FinanzOnlineRegistration = new
            {
                taxNumber = settings.TaxNumber!.Trim(),
                cashRegisterId = settings.CashRegisterId!.Trim(),
                certificateSerialNumber = settings.CertificateSerialNumber!.Trim(),
                aesKeyId = settings.AesKeyId?.Trim() ?? "",
                dryRun = true
            },
            ReceiptQrPayloads = qrCodes,
            Metadata = new
            {
                providerId = signer.ProviderId,
                providerSimulated = signer.IsSimulated,
                vatRatePercent = vatRate,
                cumulativeTurnover = cumulative
            }
        };

        var json = JsonSerializer.Serialize(depExport, new JsonSerializerOptions { WriteIndented = true });
        var docId = $"at-rksv-dep-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: AustriaComplianceRegistration.CountryCode,
            ObligationId: AustriaComplianceRegistration.RksvObligationId,
            Format: Format,
            FileName: $"rksv-dep-{context.PeriodFrom:yyyy-MM-dd}.json",
            ContentType: "application/json; charset=utf-8",
            Content: json,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: belege.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["cashRegisterId"] = settings.CashRegisterId!.Trim(),
                ["providerId"] = signer.ProviderId,
                ["providerSimulated"] = signer.IsSimulated,
                ["receiptCount"] = belege.Count,
                ["cumulativeTurnover"] = cumulative,
                ["vatRatePercent"] = vatRate,
                ["transmissionMode"] = "dry-run"
            });
    }
}
