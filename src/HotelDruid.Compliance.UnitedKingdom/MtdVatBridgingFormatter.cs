using System.Globalization;
using System.Text.Json;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.UnitedKingdom;

/// <summary>
/// Pluggable HMRC Making Tax Digital (MTD) for VAT submission provider.
/// Live HMRC OAuth2 VAT API submission requires an HMRC Developer Hub approved application
/// and HMRC Fraud Prevention headers; bridging export JSON can be uploaded via any HMRC-recognised
/// MTD bridging tool with digital links (VAT Notice 700/22).
/// </summary>
public interface IUkMtdVatProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsSimulated { get; }
    UkMtdVatReceipt SubmitReturn(UkMtdVatReturnPayload payload);
}

public sealed record UkMtdVatReturnPayload(
    string Vrn,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    decimal Box1VatDueSales,
    decimal Box2VatDueAcquisitions,
    decimal Box3TotalVatDue,
    decimal Box4VatReclaimed,
    decimal Box5NetVatDue,
    long Box6TotalValueSalesExVat,
    long Box7TotalValuePurchasesExVat,
    long Box8TotalValueGoodsSuppliedExVat,
    long Box9TotalAcquisitionsExVat);

public sealed record UkMtdVatReceipt(string ProviderId, string CorrelationId, bool IsSimulated, string Note);

public sealed class DryRunUkMtdVatSimulator : IUkMtdVatProvider
{
    public string ProviderId => "simulator-dry-run";
    public string DisplayName => "Dry-Run HMRC MTD VAT Simulator (non-transmitted)";
    public bool IsSimulated => true;

    public UkMtdVatReceipt SubmitReturn(UkMtdVatReturnPayload payload)
        => new(ProviderId, $"SIM-MTD-{payload.Vrn}-{payload.PeriodTo:yyyyMMdd}", true,
            "Dry-run bridging export only. Submit via HMRC-recognised MTD software or registered HMRC OAuth2 provider.");
}

public static class MtdVatBridgingFormatter
{
    public const string Format = "gb-mtd-vat-bridging-json";
    public const string OfficialSpecUrl = "https://www.gov.uk/government/publications/vat-notice-70022-making-tax-digital-for-vat";

    public static readonly IReadOnlyDictionary<string, IUkMtdVatProvider> Providers =
        new Dictionary<string, IUkMtdVatProvider>(StringComparer.OrdinalIgnoreCase)
        {
            ["simulator-dry-run"] = new DryRunUkMtdVatSimulator()
        };

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.UnitedKingdom?.MtdVat;
        var cfgErr = UkComplianceRegistration.ValidateMtdVat(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.MtdVatObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.UnitedKingdom.MtdVat", cfgErr));
        }

        if (context.VatRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.MtdVatObligationId,
                "hotel", "system", "Runtime VAT rate table", "ComplianceSeedRates/GB.json#gb-vat",
                "Missing dated runtime UK VAT rate table ('gb-vat')."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.VatRateTable, context.PeriodTo, "accommodation") is null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.MtdVatObligationId,
                "hotel", "system", "Runtime VAT rate table", "gb-vat/accommodation",
                $"No effective UK VAT rate on {context.PeriodTo:yyyy-MM-dd} for category 'accommodation'."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.UnitedKingdom!.MtdVat!;
        var vrn = settings.VatRegistrationNumber!.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (vrn.StartsWith("GB", StringComparison.Ordinal)) vrn = vrn[2..];

        var resolvedVat = ComplianceTaxRateResolver.Resolve(context.VatRateTable!, context.PeriodTo, "accommodation")!;
        var vatRate = resolvedVat.Amount;
        var provider = Providers[string.IsNullOrWhiteSpace(settings.SubmissionProvider) ? "simulator-dry-run" : settings.SubmissionProvider.Trim()];

        var periodInvoices = context.Invoices
            .Where(i => i.IssueDate >= context.PeriodFrom && i.IssueDate <= context.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        decimal totalNet = 0m;
        decimal totalVat = 0m;
        var digitalRecords = new List<object>();

        foreach (var inv in periodInvoices)
        {
            var gross = inv.GrossTotal > 0m ? inv.GrossTotal : inv.CityTaxTotal;
            var net = inv.NetTotal > 0m ? inv.NetTotal : Math.Round(gross / (1m + (vatRate / 100m)), 2, MidpointRounding.AwayFromZero);
            var vat = inv.TaxTotal > 0m ? inv.TaxTotal : gross - net;
            totalNet += net;
            totalVat += vat;

            digitalRecords.Add(new
            {
                documentId = inv.DocumentId,
                invoiceNumber = inv.DocumentNumber,
                timeOfSupply = inv.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                netValue = net,
                vatRatePercent = vatRate,
                vatAmount = vat,
                currency = inv.Currency
            });
        }

        var returnPayload = new UkMtdVatReturnPayload(
            Vrn: vrn,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            Box1VatDueSales: Math.Round(totalVat, 2, MidpointRounding.AwayFromZero),
            Box2VatDueAcquisitions: 0m,
            Box3TotalVatDue: Math.Round(totalVat, 2, MidpointRounding.AwayFromZero),
            Box4VatReclaimed: 0m,
            Box5NetVatDue: Math.Round(totalVat, 2, MidpointRounding.AwayFromZero),
            Box6TotalValueSalesExVat: (long)Math.Round(totalNet, 0, MidpointRounding.AwayFromZero),
            Box7TotalValuePurchasesExVat: 0,
            Box8TotalValueGoodsSuppliedExVat: 0,
            Box9TotalAcquisitionsExVat: 0);

        var receipt = provider.SubmitReturn(returnPayload);
        var export = new
        {
            schema = "hmrc-mtd-vat-bridging-v1",
            dryRun = true,
            vrn,
            periodFrom = context.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            periodTo = context.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            vatRatePercent = vatRate,
            vatRateStatus = resolvedVat.Status,
            nineBoxReturn = new
            {
                vatDueSales = returnPayload.Box1VatDueSales,
                vatDueAcquisitions = returnPayload.Box2VatDueAcquisitions,
                totalVatDue = returnPayload.Box3TotalVatDue,
                vatReclaimedCurrPeriod = returnPayload.Box4VatReclaimed,
                netVatDue = returnPayload.Box5NetVatDue,
                totalValueSalesExVAT = returnPayload.Box6TotalValueSalesExVat,
                totalValuePurchasesExVAT = returnPayload.Box7TotalValuePurchasesExVat,
                totalValueGoodsSuppliedExVAT = returnPayload.Box8TotalValueGoodsSuppliedExVat,
                totalAcquisitionsExVAT = returnPayload.Box9TotalAcquisitionsExVat
            },
            digitalRecords,
            submission = receipt
        };

        var json = JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true });
        var docId = $"gb-mtd-vat-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: UkComplianceRegistration.CountryCode,
            ObligationId: UkComplianceRegistration.MtdVatObligationId,
            Format: Format,
            FileName: $"mtd-vat-gb-{context.PeriodFrom:yyyy-MM-dd}.json",
            ContentType: "application/json; charset=utf-8",
            Content: json,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: periodInvoices.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["vrn"] = vrn,
                ["vatRatePercent"] = vatRate,
                ["box1VatDueSales"] = returnPayload.Box1VatDueSales,
                ["box5NetVatDue"] = returnPayload.Box5NetVatDue,
                ["box6TotalValueSalesExVat"] = returnPayload.Box6TotalValueSalesExVat,
                ["providerSimulated"] = receipt.IsSimulated,
                ["transmissionMode"] = "dry-run"
            });
    }
}
