using System.Net.Http.Json;
using HotelDruid.Shared;

namespace HotelDruid.Client.Services;

public sealed class MaintenanceApiService
{
    private readonly HttpClient _http;

    public MaintenanceApiService(HttpClient http) => _http = http;

    public async Task<MaintenancePreviewDto?> GetPreviewAsync(
        bool includeRetention = true,
        bool includeIndexAndCacheValidation = true)
    {
        var url = $"/api/maintenance/preview?includeRetention={includeRetention.ToString().ToLowerInvariant()}&includeIndexAndCacheValidation={includeIndexAndCacheValidation.ToString().ToLowerInvariant()}";
        using var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<MaintenancePreviewDto>();
    }

    public async Task<MaintenanceRunResultDto?> RunAsync(MaintenanceRunRequest request)
    {
        using var response = await _http.PostAsJsonAsync("/api/maintenance/run", request);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<MaintenanceRunResultDto>();
    }

    public async Task<List<MaintenanceRunHistoryItemDto>> ListRunsAsync(int limit = 50)
    {
        var url = $"/api/maintenance/runs?limit={limit}";
        return await _http.GetFromJsonAsync<List<MaintenanceRunHistoryItemDto>>(url) ?? [];
    }

    public async Task<List<MaintenanceCheckpointDto>> ListCheckpointsAsync(bool includeCompleted = false)
    {
        var url = $"/api/maintenance/checkpoints?includeCompleted={includeCompleted.ToString().ToLowerInvariant()}";
        return await _http.GetFromJsonAsync<List<MaintenanceCheckpointDto>>(url) ?? [];
    }

    public async Task<MaintenanceIndexCacheReportDto?> ValidateIndexesAsync(bool repair = false)
    {
        var url = $"/api/maintenance/indexes/validate?repair={repair.ToString().ToLowerInvariant()}";
        using var response = await _http.PostAsync(url, null);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<MaintenanceIndexCacheReportDto>();
    }
}
