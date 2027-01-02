using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace HotelDruid.Manager;

/// <summary>
/// One-shot country compliance export runner for external schedulers (cron, Windows Task Scheduler,
/// or Kubernetes CronJob). HotelDruid itself runs no internal timers or background loops.
/// </summary>
public static class ComplianceRunCli
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<string> RunAsync(
        HttpClient http,
        string baseUrl,
        string patToken,
        string countryCode,
        string? asOfDate = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("Compliance run requires --url or HOTELDRUID_URL.");
        if (string.IsNullOrWhiteSpace(patToken))
            throw new InvalidOperationException("Compliance run requires --token or HOTELDRUID_PAT (an Administrator PAT with compliance:write).");
        if (string.IsNullOrWhiteSpace(countryCode))
            throw new InvalidOperationException("Compliance run requires --country (e.g. IT).");

        var endpoint = baseUrl.TrimEnd('/') + $"/api/compliance/{Uri.EscapeDataString(countryCode.Trim().ToUpperInvariant())}/run-due";
        var payload = new
        {
            asOfDate = string.IsNullOrWhiteSpace(asOfDate) ? null : asOfDate.Trim()
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + patToken.Trim()));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        request.Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Compliance run failed ({(int)response.StatusCode}): {body}");

        return body;
    }

    /// <summary>
    /// One-shot Italy Registratore Telematico (RT) daily closure (Z-report) for cron / scheduled tasks.
    /// No timers or background services run inside the app.
    /// </summary>
    public static async Task<string> RunRtZReportAsync(
        HttpClient http,
        string baseUrl,
        string patToken,
        string? closureDate = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("RT daily closure requires --url or HOTELDRUID_URL.");
        if (string.IsNullOrWhiteSpace(patToken))
            throw new InvalidOperationException("RT daily closure requires --token or HOTELDRUID_PAT (an Administrator PAT).");

        var endpoint = baseUrl.TrimEnd('/') + "/api/compliance/it/rt/z-report";
        var payload = new
        {
            closureDate = string.IsNullOrWhiteSpace(closureDate) ? null : closureDate.Trim()
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + patToken.Trim()));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        request.Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"RT daily closure failed ({(int)response.StatusCode}): {body}");

        return body;
    }
}
