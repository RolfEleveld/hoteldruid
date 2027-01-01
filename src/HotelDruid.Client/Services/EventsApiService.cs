using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Client.Services;

public sealed class EventsApiService
{
    private readonly HttpClient _http;

    public EventsApiService(HttpClient http) => _http = http;

    public async Task<List<EventTypeDescriptor>> ListTypesAsync()
        => await _http.GetFromJsonAsync<List<EventTypeDescriptor>>("/api/events/types") ?? [];

    public async Task<List<EventFormatDescriptor>> ListFormatsAsync()
        => await _http.GetFromJsonAsync<List<EventFormatDescriptor>>("/api/events/formats") ?? [];

    public async Task<List<EventSubscriptionDto>> ListSubscriptionsAsync()
        => await _http.GetFromJsonAsync<List<EventSubscriptionDto>>("/api/events/subscriptions") ?? [];

    public async Task<(EventSubscriptionDto? Subscription, string? Error)> CreateSubscriptionAsync(EventSubscriptionRequest request)
    {
        using var response = await _http.PostAsJsonAsync("/api/events/subscriptions", request);
        if (!response.IsSuccessStatusCode)
            return (null, await ReadErrorAsync(response));
        return (await response.Content.ReadFromJsonAsync<EventSubscriptionDto>(), null);
    }

    public async Task<(EventSubscriptionDto? Subscription, string? Error)> UpdateSubscriptionAsync(string id, EventSubscriptionRequest request)
    {
        using var response = await _http.PutAsJsonAsync($"/api/events/subscriptions/{Uri.EscapeDataString(id)}", request);
        if (!response.IsSuccessStatusCode)
            return (null, await ReadErrorAsync(response));
        return (await response.Content.ReadFromJsonAsync<EventSubscriptionDto>(), null);
    }

    public async Task<bool> DeleteSubscriptionAsync(string id)
    {
        using var response = await _http.DeleteAsync($"/api/events/subscriptions/{Uri.EscapeDataString(id)}");
        return response.IsSuccessStatusCode;
    }

    public async Task<List<EventDeliveryDto>> ListDeliveriesAsync(string? status = null, int limit = 100)
    {
        var qs = new List<string> { $"limit={limit}" };
        if (!string.IsNullOrWhiteSpace(status))
            qs.Add($"status={Uri.EscapeDataString(status)}");
        return await _http.GetFromJsonAsync<List<EventDeliveryDto>>("/api/events/deliveries?" + string.Join("&", qs)) ?? [];
    }

    public async Task<RetryDeliveriesResult?> RetryDeliveriesAsync(RetryDeliveriesRequest request)
    {
        using var response = await _http.PostAsJsonAsync("/api/events/deliveries/retry", request);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<RetryDeliveriesResult>();
    }

    public async Task<string> QueryEventsRawAsync(string? type = null, string? format = "json", int limit = 50)
    {
        var qs = new List<string>
        {
            $"format={Uri.EscapeDataString(string.IsNullOrWhiteSpace(format) ? "json" : format)}",
            $"limit={limit}"
        };
        if (!string.IsNullOrWhiteSpace(type))
            qs.Add($"type={Uri.EscapeDataString(type)}");
        using var response = await _http.GetAsync("/api/events?" + string.Join("&", qs));
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                return err.GetString() ?? text;
        }
        catch { }
        return string.IsNullOrWhiteSpace(text) ? $"HTTP {(int)response.StatusCode}" : text;
    }
}
