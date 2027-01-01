using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace HotelDruid.Manager;

/// <summary>
/// One-shot webhook delivery retry command for external schedulers (cron, Windows Task Scheduler,
/// or a container/Kubernetes CronJob). HotelDruid itself runs no internal timers or background loops.
/// </summary>
public static class EventsRetryCli
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<string> RunAsync(
        HttpClient http,
        string baseUrl,
        string patToken,
        string? subscriptionId = null,
        string? deliveryId = null,
        int? limit = null,
        bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("Events retry requires --url or HOTELDRUID_URL.");
        if (string.IsNullOrWhiteSpace(patToken))
            throw new InvalidOperationException("Events retry requires --token or HOTELDRUID_PAT (an Administrator PAT with events:write).");

        var endpoint = baseUrl.TrimEnd('/') + "/api/events/deliveries/retry";
        var payload = new
        {
            subscriptionId = string.IsNullOrWhiteSpace(subscriptionId) ? null : subscriptionId.Trim(),
            deliveryId = string.IsNullOrWhiteSpace(deliveryId) ? null : deliveryId.Trim(),
            limit,
            dryRun,
            trigger = "cli"
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + patToken.Trim()));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        request.Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Events retry failed ({(int)response.StatusCode}): {body}");

        return body;
    }
}
