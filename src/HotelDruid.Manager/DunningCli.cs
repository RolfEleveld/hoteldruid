using System.Net.Http.Headers;

namespace HotelDruid.Manager;

/// <summary>
/// One-shot dunning runner invoked by an external scheduler (cron, Windows Task Scheduler,
/// or a container/Kubernetes CronJob). HotelDruid itself runs no internal timers.
/// </summary>
public static class DunningCli
{
    public static async Task<string> RunAsync(
        HttpClient http,
        string baseUrl,
        string patToken,
        string? propertyId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("Dunning run requires --url or HOTELDRUID_URL.");
        if (string.IsNullOrWhiteSpace(patToken))
            throw new InvalidOperationException("Dunning run requires --token or HOTELDRUID_PAT (an Administrator PAT).");

        var endpoint = baseUrl.TrimEnd('/') + "/api/billing/dunning/run";
        if (!string.IsNullOrWhiteSpace(propertyId))
            endpoint += "?propertyId=" + Uri.EscapeDataString(propertyId.Trim());

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", patToken.Trim());

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Dunning run failed ({(int)response.StatusCode}): {body}");

        return body;
    }
}
