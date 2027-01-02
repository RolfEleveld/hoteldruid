using System.Globalization;
using System.Text;

namespace HotelDruid.Shared.Compliance;

/// <summary>
/// Runtime-configurable, date-effective accommodation / tourist tax rate table for one municipality
/// (or region) in a country pack. Persisted in the file store so tax rates and rules are never
/// hardcoded in code; defaults ship only as seed JSON files with Status = "verify".
/// </summary>
public sealed class ComplianceTaxRateTable
{
    public string CountryCode { get; set; } = "";
    public string MunicipalityKey { get; set; } = "";
    public string MunicipalityName { get; set; } = "";
    public string? Region { get; set; }
    /// <summary>"verify" for unreviewed seed defaults; "verified" once confirmed by the hotel Admin.</summary>
    public string Status { get; set; } = "verify";
    public string? SourceUrl { get; set; }
    public DateOnly? VerifiedOn { get; set; }
    /// <summary>"daily", "monthly", "quarterly", "semiannual", or "annual".</summary>
    public string FilingFrequency { get; set; } = "quarterly";
    public string DeadlineRule { get; set; } = "";
    public string? PortalName { get; set; }
    public string Currency { get; set; } = "EUR";
    public List<ComplianceTaxRatePeriod> Periods { get; set; } = [];
}

public sealed class ComplianceTaxRatePeriod
{
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string? LegalReference { get; set; }
    public List<ComplianceTaxRateRule> Rates { get; set; } = [];
    public List<ComplianceTaxExemptionRule> Exemptions { get; set; } = [];
}

public sealed class ComplianceTaxRateRule
{
    public string CategoryCode { get; set; } = "";
    public string Label { get; set; } = "";
    public int? Stars { get; set; }
    /// <summary>"fixed" (EUR per person-night) or "percentage" (% of net accommodation charge).</summary>
    public string RateType { get; set; } = "fixed";
    public decimal Amount { get; set; }
    public decimal? MunicipalSurcharge { get; set; }
    public int? MaxTaxableNights { get; set; }
}

public sealed class ComplianceTaxExemptionRule
{
    public string Code { get; set; } = "";
    public string Label { get; set; } = "";
    public string? LegalNote { get; set; }
}

public sealed record ComplianceTaxRateLookupResult(
    string MunicipalityKey,
    string MunicipalityName,
    DateOnly AsOfDate,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string CategoryCode,
    string Label,
    string RateType,
    decimal Amount,
    decimal MunicipalSurcharge,
    int? MaxTaxableNights,
    string Currency,
    string Status,
    string? SourceUrl,
    DateOnly? VerifiedOn,
    IReadOnlyList<ComplianceTaxExemptionRule> Exemptions);

/// <summary>Annual export/import bundle carrying provenance metadata.</summary>
public sealed class ComplianceTaxRateBundle
{
    public string SchemaVersion { get; set; } = "1.0";
    public string CountryCode { get; set; } = "";
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
    public string? SourceUrl { get; set; }
    public DateOnly? VerifiedOn { get; set; }
    public List<ComplianceTaxRateTable> Tables { get; set; } = [];
}

public sealed record ComplianceTaxRateDiffItem(
    string MunicipalityKey,
    string Action,
    string Summary);

public sealed record ComplianceTaxRateImportPreview(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<ComplianceTaxRateDiffItem> Changes);

public static class ComplianceTaxRateResolver
{
    public static ComplianceTaxRateLookupResult? Resolve(
        ComplianceTaxRateTable? table,
        DateOnly asOfDate,
        string? categoryCode = null)
    {
        if (table is null || table.Periods.Count == 0)
            return null;

        var period = table.Periods
            .Where(p => p.EffectiveFrom <= asOfDate && (p.EffectiveTo is null || asOfDate <= p.EffectiveTo.Value))
            .OrderByDescending(p => p.EffectiveFrom)
            .FirstOrDefault();

        if (period is null || period.Rates.Count == 0)
            return null;

        ComplianceTaxRateRule? rule = null;
        if (!string.IsNullOrWhiteSpace(categoryCode))
        {
            rule = period.Rates.FirstOrDefault(r =>
                string.Equals(r.CategoryCode, categoryCode.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        rule ??= period.Rates[0];

        return new ComplianceTaxRateLookupResult(
            table.MunicipalityKey,
            table.MunicipalityName,
            asOfDate,
            period.EffectiveFrom,
            period.EffectiveTo,
            rule.CategoryCode,
            rule.Label,
            rule.RateType,
            rule.Amount,
            rule.MunicipalSurcharge ?? 0m,
            rule.MaxTaxableNights,
            string.IsNullOrWhiteSpace(table.Currency) ? "EUR" : table.Currency,
            table.Status,
            table.SourceUrl,
            table.VerifiedOn,
            period.Exemptions);
    }

    public static List<string> ValidateTable(ComplianceTaxRateTable? table, string? expectedCountryCode = null)
    {
        var errors = new List<string>();
        if (table is null)
        {
            errors.Add("Rate table is null.");
            return errors;
        }
        if (string.IsNullOrWhiteSpace(table.CountryCode) || table.CountryCode.Trim().Length != 2)
            errors.Add("CountryCode must be a 2-letter ISO code.");
        else if (!string.IsNullOrWhiteSpace(expectedCountryCode)
                 && !string.Equals(table.CountryCode.Trim(), expectedCountryCode.Trim(), StringComparison.OrdinalIgnoreCase))
            errors.Add($"CountryCode '{table.CountryCode}' does not match expected '{expectedCountryCode}'.");

        if (string.IsNullOrWhiteSpace(table.MunicipalityKey))
            errors.Add("MunicipalityKey is required.");
        if (string.IsNullOrWhiteSpace(table.MunicipalityName))
            errors.Add($"Table '{table.MunicipalityKey}': MunicipalityName is required.");

        var status = (table.Status ?? "").Trim().ToLowerInvariant();
        if (status is not ("verify" or "verified"))
            errors.Add($"Table '{table.MunicipalityKey}': Status must be 'verify' or 'verified'.");

        var freq = (table.FilingFrequency ?? "").Trim().ToLowerInvariant();
        if (freq is not ("daily" or "monthly" or "quarterly" or "semiannual" or "annual"))
            errors.Add($"Table '{table.MunicipalityKey}': FilingFrequency must be 'daily', 'monthly', 'quarterly', 'semiannual', or 'annual'.");

        if (table.Periods is null || table.Periods.Count == 0)
        {
            errors.Add($"Table '{table.MunicipalityKey}': at least one effective-dated period is required.");
            return errors;
        }

        var ordered = table.Periods.OrderBy(p => p.EffectiveFrom).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var p = ordered[i];
            if (p.EffectiveTo.HasValue && p.EffectiveTo.Value < p.EffectiveFrom)
                errors.Add($"Table '{table.MunicipalityKey}': period starting {p.EffectiveFrom:yyyy-MM-dd} has EffectiveTo before EffectiveFrom.");
            if (i > 0)
            {
                var prev = ordered[i - 1];
                if (prev.EffectiveTo is null || prev.EffectiveTo.Value >= p.EffectiveFrom)
                    errors.Add($"Table '{table.MunicipalityKey}': overlapping periods {prev.EffectiveFrom:yyyy-MM-dd} and {p.EffectiveFrom:yyyy-MM-dd}.");
            }
            if (p.Rates is null || p.Rates.Count == 0)
            {
                errors.Add($"Table '{table.MunicipalityKey}': period {p.EffectiveFrom:yyyy-MM-dd} must define at least one rate rule.");
                continue;
            }
            foreach (var r in p.Rates)
            {
                if (string.IsNullOrWhiteSpace(r.CategoryCode))
                    errors.Add($"Table '{table.MunicipalityKey}': rate CategoryCode is required.");
                var rt = (r.RateType ?? "").Trim().ToLowerInvariant();
                if (rt is not ("fixed" or "percentage"))
                    errors.Add($"Table '{table.MunicipalityKey}' ({r.CategoryCode}): RateType must be 'fixed' or 'percentage'.");
                if (r.Amount < 0)
                    errors.Add($"Table '{table.MunicipalityKey}' ({r.CategoryCode}): Amount cannot be negative.");
                if (rt == "percentage" && r.Amount > 100)
                    errors.Add($"Table '{table.MunicipalityKey}' ({r.CategoryCode}): percentage Amount cannot exceed 100.");
                if (r.MaxTaxableNights is < 0)
                    errors.Add($"Table '{table.MunicipalityKey}' ({r.CategoryCode}): MaxTaxableNights cannot be negative.");
            }
        }

        return errors;
    }

    public static string ExportCsv(IEnumerable<ComplianceTaxRateTable> tables)
    {
        var sb = new StringBuilder();
        sb.Append("country_code,municipality_key,municipality_name,region,status,source_url,verified_on,filing_frequency,deadline_rule,portal_name,currency,effective_from,effective_to,category_code,label,stars,rate_type,amount,municipal_surcharge,max_taxable_nights\n");
        foreach (var t in tables.OrderBy(x => x.MunicipalityKey, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var p in t.Periods.OrderBy(x => x.EffectiveFrom))
            {
                foreach (var r in p.Rates)
                {
                    sb.Append(Csv(t.CountryCode)).Append(',')
                      .Append(Csv(t.MunicipalityKey)).Append(',')
                      .Append(Csv(t.MunicipalityName)).Append(',')
                      .Append(Csv(t.Region ?? "")).Append(',')
                      .Append(Csv(t.Status)).Append(',')
                      .Append(Csv(t.SourceUrl ?? "")).Append(',')
                      .Append(p.EffectiveFrom == default ? "" : t.VerifiedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "").Append(',')
                      .Append(Csv(t.FilingFrequency)).Append(',')
                      .Append(Csv(t.DeadlineRule)).Append(',')
                      .Append(Csv(t.PortalName ?? "")).Append(',')
                      .Append(Csv(t.Currency)).Append(',')
                      .Append(p.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
                      .Append(p.EffectiveTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "").Append(',')
                      .Append(Csv(r.CategoryCode)).Append(',')
                      .Append(Csv(r.Label)).Append(',')
                      .Append(r.Stars?.ToString(CultureInfo.InvariantCulture) ?? "").Append(',')
                      .Append(Csv(r.RateType)).Append(',')
                      .Append(r.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                      .Append((r.MunicipalSurcharge ?? 0m).ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                      .Append(r.MaxTaxableNights?.ToString(CultureInfo.InvariantCulture) ?? "").Append('\n');
                }
            }
        }
        return sb.ToString();
    }

    private static string Csv(string v)
        => v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r')
            ? "\"" + v.Replace("\"", "\"\"") + "\""
            : v;
}
