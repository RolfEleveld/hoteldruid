using System.Text.Json;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Api.Services;

/// <summary>
/// Persists runtime-editable, date-effective municipality/region tax rate tables in the file store
/// (collection "compliance_tax_rates"), automatically seeding from ComplianceSeedRates/{CC}.json on
/// first read, and providing annual JSON/CSV export + validated import with diff preview.
/// </summary>
public sealed class ComplianceTaxRateService(IKeyValueStore store, IBillingClock clock)
{
    public const string Collection = "compliance_tax_rates";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string Key(string countryCode, string municipalityKey)
        => $"{countryCode.Trim().ToUpperInvariant()}--{municipalityKey.Trim().ToLowerInvariant()}";

    public async Task<List<ComplianceTaxRateTable>> ListAsync(string countryCode)
    {
        var cc = countryCode.Trim().ToUpperInvariant();
        await EnsureSeededAsync(cc);
        var all = await store.ListAsync<ComplianceTaxRateTable>(Collection);
        return all
            .Where(t => string.Equals(t.CountryCode, cc, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.MunicipalityKey, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<ComplianceTaxRateTable?> GetAsync(string countryCode, string municipalityKey)
    {
        var cc = countryCode.Trim().ToUpperInvariant();
        await EnsureSeededAsync(cc);
        return await store.GetAsync<ComplianceTaxRateTable>(Collection, Key(cc, municipalityKey));
    }

    public async Task<(ComplianceTaxRateTable? Saved, List<string> Errors)> SaveAsync(
        string countryCode, string municipalityKey, ComplianceTaxRateTable table)
    {
        var cc = countryCode.Trim().ToUpperInvariant();
        table.CountryCode = cc;
        table.MunicipalityKey = municipalityKey.Trim().ToLowerInvariant();
        var errors = ComplianceTaxRateResolver.ValidateTable(table, cc);
        if (errors.Count > 0)
            return (null, errors);

        await store.PutAsync(Collection, Key(cc, table.MunicipalityKey), table);
        return (table, []);
    }

    public async Task<ComplianceTaxRateBundle> ExportBundleAsync(string countryCode)
    {
        var cc = countryCode.Trim().ToUpperInvariant();
        var tables = await ListAsync(cc);
        return new ComplianceTaxRateBundle
        {
            SchemaVersion = "1.0",
            CountryCode = cc,
            ExportedAtUtc = clock.UtcNow,
            SourceUrl = tables.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.SourceUrl))?.SourceUrl,
            VerifiedOn = tables.Where(t => t.VerifiedOn.HasValue).Select(t => t.VerifiedOn).Max(),
            Tables = tables
        };
    }

    public async Task<ComplianceTaxRateImportPreview> PreviewImportAsync(string countryCode, ComplianceTaxRateBundle? bundle)
    {
        var cc = countryCode.Trim().ToUpperInvariant();
        var errors = new List<string>();
        if (bundle is null || bundle.Tables is null || bundle.Tables.Count == 0)
        {
            errors.Add("Import bundle must contain at least one tax rate table.");
            return new ComplianceTaxRateImportPreview(false, errors, []);
        }

        if (!string.IsNullOrWhiteSpace(bundle.CountryCode)
            && !string.Equals(bundle.CountryCode.Trim(), cc, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Bundle countryCode '{bundle.CountryCode}' does not match '{cc}'.");
        }

        var existing = (await ListAsync(cc)).ToDictionary(t => t.MunicipalityKey, StringComparer.OrdinalIgnoreCase);
        var changes = new List<ComplianceTaxRateDiffItem>();

        foreach (var table in bundle.Tables)
        {
            var tErrors = ComplianceTaxRateResolver.ValidateTable(table, cc);
            errors.AddRange(tErrors);
            if (tErrors.Count > 0) continue;

            var mk = table.MunicipalityKey.Trim().ToLowerInvariant();
            if (!existing.TryGetValue(mk, out var prev))
            {
                changes.Add(new ComplianceTaxRateDiffItem(mk, "Added",
                    $"New municipality '{table.MunicipalityName}' ({table.Periods.Count} period(s), status '{table.Status}')."));
            }
            else
            {
                var prevJson = JsonSerializer.Serialize(prev, JsonOpts);
                var nextJson = JsonSerializer.Serialize(table, JsonOpts);
                if (string.Equals(prevJson, nextJson, StringComparison.Ordinal))
                {
                    changes.Add(new ComplianceTaxRateDiffItem(mk, "Unchanged", "No changes."));
                }
                else
                {
                    var prevPeriods = prev.Periods.Count;
                    var nextPeriods = table.Periods.Count;
                    var prevRates = prev.Periods.Sum(p => p.Rates.Count);
                    var nextRates = table.Periods.Sum(p => p.Rates.Count);
                    changes.Add(new ComplianceTaxRateDiffItem(mk, "Updated",
                        $"Periods: {prevPeriods} -> {nextPeriods}; rates: {prevRates} -> {nextRates}; status: {prev.Status} -> {table.Status}; verifiedOn: {prev.VerifiedOn:yyyy-MM-dd} -> {table.VerifiedOn:yyyy-MM-dd}."));
                }
            }
        }

        return new ComplianceTaxRateImportPreview(errors.Count == 0, errors, changes);
    }

    public async Task<ComplianceTaxRateImportPreview> ApplyImportAsync(string countryCode, ComplianceTaxRateBundle? bundle)
    {
        var preview = await PreviewImportAsync(countryCode, bundle);
        if (!preview.IsValid || bundle is null)
            return preview;

        var cc = countryCode.Trim().ToUpperInvariant();
        foreach (var table in bundle.Tables)
        {
            table.CountryCode = cc;
            table.MunicipalityKey = table.MunicipalityKey.Trim().ToLowerInvariant();
            await store.PutAsync(Collection, Key(cc, table.MunicipalityKey), table);
        }
        return preview;
    }

    private async Task EnsureSeededAsync(string countryCode)
    {
        var all = await store.ListAsync<ComplianceTaxRateTable>(Collection);
        if (all.Any(t => string.Equals(t.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase)))
            return;

        var seedPath = Path.Combine(AppContext.BaseDirectory, "ComplianceSeedRates", $"{countryCode}.json");
        if (!File.Exists(seedPath))
            return;

        var json = await File.ReadAllTextAsync(seedPath);
        var bundle = JsonSerializer.Deserialize<ComplianceTaxRateBundle>(json, JsonOpts);
        if (bundle?.Tables is null) return;

        foreach (var table in bundle.Tables)
        {
            if (ComplianceTaxRateResolver.ValidateTable(table, countryCode).Count == 0)
            {
                table.CountryCode = countryCode;
                table.MunicipalityKey = table.MunicipalityKey.Trim().ToLowerInvariant();
                await store.PutAsync(Collection, Key(countryCode, table.MunicipalityKey), table);
            }
        }
    }
}
