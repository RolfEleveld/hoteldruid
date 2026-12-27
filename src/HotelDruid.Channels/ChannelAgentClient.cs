using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

namespace HotelDruid.Channels;

/// <summary>
/// Local agent calls to the hotel API. Service-account mode uses loopback with
/// no PAT. PAT mode sends Authorization: Basic with an empty username, as the
/// hotel API requires.
/// </summary>
public sealed class ChannelAgentClient
{
    private readonly HttpClient _http;
    private readonly ChannelFileStore _store;

    public ChannelAgentClient(HttpClient http, ChannelFileStore store)
    {
        _http = http;
        _store = store;
    }

    public async Task<ChannelTickResult> TickAsync(ChannelAgentSettings settings, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Combine(settings.HotelUrl, "/api/channels/agent/tick"));
        var signed = await SignAsync(request, settings);
        if (signed is not null)
            return signed;

        using var response = await _http.SendAsync(request, cancellationToken);
        try
        {
            var body = await response.Content.ReadFromJsonAsync<ChannelTickResult>(Json, cancellationToken);
            if (body is not null && (!string.IsNullOrWhiteSpace(body.Result) || body.Ok || !string.IsNullOrWhiteSpace(body.Error)))
                return body;
        }
        catch (Exception)
        {
            // Fall through to the HTTP status when the hotel did not return a tick result.
        }

        return new ChannelTickResult
        {
            Ok = false,
            Result = "http-" + (int)response.StatusCode,
            Error = "http-" + (int)response.StatusCode
        };
    }

    public async Task<T?> GetAsync<T>(ChannelAgentSettings settings, string path, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Combine(settings.HotelUrl, path));
        var signed = await SignAsync(request, settings);
        if (signed is not null)
            return default;
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return default;
        return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
    }

    public async Task<bool> PostAsync<T>(ChannelAgentSettings settings, string path, T body, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Combine(settings.HotelUrl, path))
        {
            Content = JsonContent.Create(body, options: Json)
        };
        var signed = await SignAsync(request, settings);
        if (signed is not null)
            return false;
        using var response = await _http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<(ChannelDelivery? Delivery, string? Error)> PostReservationAsync(
        ChannelAgentSettings settings,
        ChannelIncomingReservation reservation,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Combine(settings.HotelUrl, "/api/channels/reservations"))
        {
            Content = JsonContent.Create(reservation, options: Json)
        };
        var signed = await SignAsync(request, settings);
        if (signed is not null)
            return (null, signed.Error);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return (null, "http-" + (int)response.StatusCode);
        var delivery = await response.Content.ReadFromJsonAsync<ChannelDelivery>(Json, cancellationToken);
        return delivery is null ? (null, "empty-result") : (delivery, null);
    }

    public async Task<string?> ReadHostedTokenAsync(ChannelAgentSettings settings)
    {
        var path = string.IsNullOrWhiteSpace(settings.HostedTokenPath)
            ? Path.Combine(_store.AgentDirectory, ChannelLimits.HostedTokenFileName)
            : settings.HostedTokenPath;
        if (!File.Exists(path))
            return null;
        var text = (await File.ReadAllTextAsync(path)).Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public static AuthenticationHeaderValue Basic(string pat)
        => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));

    private async Task<ChannelTickResult?> SignAsync(HttpRequestMessage request, ChannelAgentSettings settings)
    {
        request.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);
        var mode = (settings.AuthMode ?? ChannelLimits.AuthServiceAccount).Trim().ToLowerInvariant();
        if (mode != ChannelLimits.AuthPat)
            return null;

        var secret = await _store.ReadPatFileAsync(settings.PatPath);
        if (string.IsNullOrWhiteSpace(secret))
        {
            return new ChannelTickResult
            {
                Ok = false,
                Result = "pat-missing",
                Error = "pat-missing"
            };
        }

        request.Headers.Authorization = Basic(secret);
        return null;
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static string Combine(string root, string path)
        => root.TrimEnd('/') + path;
}
