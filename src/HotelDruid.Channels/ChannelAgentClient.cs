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
        request.Headers.TryAddWithoutValidation(ChannelLimits.AgentHeader, ChannelLimits.AgentHeaderValue);

        var mode = (settings.AuthMode ?? ChannelLimits.AuthServiceAccount).Trim().ToLowerInvariant();
        if (mode == ChannelLimits.AuthPat)
        {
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
        }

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

    public static AuthenticationHeaderValue Basic(string pat)
        => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));

    private static readonly System.Text.Json.JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static string Combine(string root, string path)
        => root.TrimEnd('/') + path;
}
