using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace HotelDruid.Manager;

/// <summary>
/// One-shot data maintenance runner invoked by an external scheduler (cron, Windows Task Scheduler,
/// or a container/Kubernetes CronJob). HotelDruid itself runs no internal timers.
/// </summary>
public static class DataMaintenanceCli
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<string> RunAsync(
        HttpClient http,
        string baseUrl,
        string patToken,
        bool dryRun = false,
        int? batchSize = null,
        string? resumeToken = null,
        bool includeRetention = true,
        bool includeIndexAndCacheValidation = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("Data maintenance requires --url or HOTELDRUID_URL.");
        if (string.IsNullOrWhiteSpace(patToken))
            throw new InvalidOperationException("Data maintenance requires --token or HOTELDRUID_PAT (an Administrator PAT).");

        var endpoint = baseUrl.TrimEnd('/') + "/api/maintenance/run";
        var payload = new
        {
            dryRun,
            batchSize,
            resumeToken = string.IsNullOrWhiteSpace(resumeToken) ? null : resumeToken.Trim(),
            includeRetention,
            includeIndexAndCacheValidation,
            trigger = "cli"
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", patToken.Trim());
        request.Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Data maintenance failed ({(int)response.StatusCode}): {body}");

        return body;
    }
}
