using System.Net.Http.Json;
using HotelDruid.Shared;

namespace HotelDruid.Client.Services;

public sealed class PrivacyApiService
{
    private readonly HttpClient _http;

    public PrivacyApiService(HttpClient http) => _http = http;

    public async Task<List<PrivacySubjectMatchDto>> FindSubjectsAsync(string query)
    {
        var url = $"/api/privacy/subjects?q={Uri.EscapeDataString(query ?? "")}";
        return await _http.GetFromJsonAsync<List<PrivacySubjectMatchDto>>(url) ?? [];
    }

    public async Task<PrivacyDataMapDto?> GetDataMapAsync(string subjectId)
    {
        var url = $"/api/privacy/subjects/{Uri.EscapeDataString(subjectId)}/data-map";
        using var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PrivacyDataMapDto>();
    }

    public string GetExportUrl(string subjectId, string format)
        => $"/api/privacy/subjects/{Uri.EscapeDataString(subjectId)}/export?format={Uri.EscapeDataString(format)}";

    public async Task<PrivacyRectifyResultDto?> RectifyAsync(string subjectId, PrivacyRectifyRequest request)
    {
        var url = $"/api/privacy/subjects/{Uri.EscapeDataString(subjectId)}/rectify";
        using var response = await _http.PostAsJsonAsync(url, request);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PrivacyRectifyResultDto>();
    }

    public async Task<PrivacyErasePreviewDto?> PreviewEraseAsync(string subjectId)
    {
        var url = $"/api/privacy/subjects/{Uri.EscapeDataString(subjectId)}/erase/preview";
        using var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PrivacyErasePreviewDto>();
    }

    public async Task<PrivacyEraseResultDto?> ExecuteEraseAsync(string subjectId, PrivacyEraseRequest request)
    {
        var url = $"/api/privacy/subjects/{Uri.EscapeDataString(subjectId)}/erase";
        using var response = await _http.PostAsJsonAsync(url, request);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PrivacyEraseResultDto>();
    }

    public async Task<List<PrivacyRequestLogDto>> ListRequestsAsync(string? status = null, string? type = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(status)) parts.Add("status=" + Uri.EscapeDataString(status));
        if (!string.IsNullOrWhiteSpace(type)) parts.Add("type=" + Uri.EscapeDataString(type));
        var url = "/api/privacy/requests" + (parts.Count > 0 ? "?" + string.Join("&", parts) : "");
        return await _http.GetFromJsonAsync<List<PrivacyRequestLogDto>>(url) ?? [];
    }

    public async Task<PrivacyRequestLogDto?> CreateRequestAsync(PrivacyRequestCreateDto request)
    {
        using var response = await _http.PostAsJsonAsync("/api/privacy/requests", request);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PrivacyRequestLogDto>();
    }

    public async Task<PrivacyRequestLogDto?> UpdateRequestAsync(string id, PrivacyRequestUpdateDto request)
    {
        var url = $"/api/privacy/requests/{Uri.EscapeDataString(id)}";
        using var response = await _http.PutAsJsonAsync(url, request);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PrivacyRequestLogDto>();
    }

    public async Task<PrivacyRetentionOverviewDto?> GetRetentionOverviewAsync()
        => await _http.GetFromJsonAsync<PrivacyRetentionOverviewDto>("/api/privacy/retention-rules");
}
