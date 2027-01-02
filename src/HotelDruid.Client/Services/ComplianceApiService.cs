using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Client.Services;

public sealed class ComplianceApiService(HttpClient http)
{
    public async Task<List<CompliancePackSummaryDto>> ListPacksAsync()
        => await http.GetFromJsonAsync<List<CompliancePackSummaryDto>>("/api/compliance/packs") ?? [];

    public async Task<List<ComplianceFieldRequirement>> GetActiveGuestFieldsAsync(string? countryCode = null)
    {
        var url = string.IsNullOrWhiteSpace(countryCode)
            ? "/api/compliance/active-fields"
            : $"/api/compliance/active-fields?countryCode={Uri.EscapeDataString(countryCode)}";
        try
        {
            return await http.GetFromJsonAsync<List<ComplianceFieldRequirement>>(url) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public async Task<CompliancePackStatusDto?> GetPackStatusAsync(string countryCode, DateOnly? from = null, DateOnly? to = null)
    {
        var qs = new List<string>();
        if (from.HasValue) qs.Add($"periodFrom={from.Value:yyyy-MM-dd}");
        if (to.HasValue) qs.Add($"periodTo={to.Value:yyyy-MM-dd}");
        var url = $"/api/compliance/{Uri.EscapeDataString(countryCode)}" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await http.GetFromJsonAsync<CompliancePackStatusDto>(url);
    }

    public async Task<SystemConfiguration?> GetSystemConfigurationAsync()
        => await http.GetFromJsonAsync<SystemConfiguration>("/api/system/configuration");

    public async Task<(bool Ok, string? Error)> SaveSystemConfigurationAsync(SystemConfiguration config)
    {
        using var resp = await http.PutAsJsonAsync("/api/system/configuration", config);
        if (resp.IsSuccessStatusCode)
            return (true, null);
        return (false, await ReadErrorAsync(resp));
    }

    public async Task<(ComplianceValidationResult? Result, string? Error)> ValidateObligationAsync(string countryCode, string obligationId, DateOnly? from, DateOnly? to)
    {
        using var resp = await http.PostAsJsonAsync(
            $"/api/compliance/{Uri.EscapeDataString(countryCode)}/obligations/{Uri.EscapeDataString(obligationId)}/validate",
            new CompliancePeriodRequest(from, to));
        if (!resp.IsSuccessStatusCode)
            return (null, await ReadErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ComplianceValidationResult>(), null);
    }

    public async Task<(ComplianceDocumentRecord? Document, List<ComplianceMissingItem> Missing, string? Error)> GenerateObligationAsync(
        string countryCode, string obligationId, DateOnly? from, DateOnly? to)
    {
        using var resp = await http.PostAsJsonAsync(
            $"/api/compliance/{Uri.EscapeDataString(countryCode)}/obligations/{Uri.EscapeDataString(obligationId)}/generate",
            new CompliancePeriodRequest(from, to));
        if (resp.IsSuccessStatusCode)
            return (await resp.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(), [], null);

        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : body;
            var missing = new List<ComplianceMissingItem>();
            if (doc.RootElement.TryGetProperty("missingItems", out var m))
                missing = JsonSerializer.Deserialize<List<ComplianceMissingItem>>(m.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
            return (null, missing, err);
        }
        catch
        {
            return (null, [], string.IsNullOrWhiteSpace(body) ? resp.ReasonPhrase : body);
        }
    }

    public async Task<List<ComplianceDocumentRecord>> ListDocumentsAsync(string countryCode, string? obligationId = null)
    {
        var url = $"/api/compliance/{Uri.EscapeDataString(countryCode)}/documents"
            + (string.IsNullOrWhiteSpace(obligationId) ? "" : $"?obligationId={Uri.EscapeDataString(obligationId)}");
        return await http.GetFromJsonAsync<List<ComplianceDocumentRecord>>(url) ?? [];
    }

    public async Task<(ComplianceRunDueResult? Result, string? Error)> RunDueAsync(string countryCode, DateOnly? asOfDate = null)
    {
        using var resp = await http.PostAsJsonAsync(
            $"/api/compliance/{Uri.EscapeDataString(countryCode)}/run-due",
            new ComplianceRunDueRequest(asOfDate));
        if (!resp.IsSuccessStatusCode)
            return (null, await ReadErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ComplianceRunDueResult>(), null);
    }

    public string GetDownloadUrl(string countryCode, string documentId)
        => $"/api/compliance/{Uri.EscapeDataString(countryCode)}/documents/{Uri.EscapeDataString(documentId)}";

    private static async Task<string> ReadErrorAsync(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && !string.IsNullOrWhiteSpace(e.GetString()))
                return e.GetString()!;
        }
        catch { }
        return string.IsNullOrWhiteSpace(body) ? $"HTTP {(int)resp.StatusCode}" : body;
    }
}
