using System.Net.Http.Headers;
using System.Text;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Posts website widget quotes and stay requests to the hosted agent.
/// </summary>
public sealed class WebsiteHostClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _token;

    public WebsiteHostClient(WebsiteServeOptions options)
    {
        _token = (options.Token ?? "").Trim();
        if (options.Handler is not null)
        {
            _http = new HttpClient(options.Handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        }

        _ownsHttp = true;
        var hosted = (options.HostedUrl ?? "").Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(hosted))
            _http.BaseAddress = new Uri(hosted + "/");
    }

    public WebsiteHostClient(HttpClient http, string token)
    {
        _http = http;
        _ownsHttp = false;
        _token = (token ?? "").Trim();
    }

    public Task<(int Status, string Body, string ContentType)> QuoteAsync(
        string? query,
        string? authorization,
        CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Get, "api/widget/quotes" + NormalizeQuery(query), null, authorization, cancellationToken);

    public Task<(int Status, string Body, string ContentType)> RequestAsync(
        string json,
        string? authorization,
        CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Post, "api/widget/requests", json, authorization, cancellationToken);

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }

    private async Task<(int Status, string Body, string ContentType)> SendAsync(
        HttpMethod method,
        string path,
        string? json,
        string? authorization,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        var bearer = Bearer(authorization);
        if (!string.IsNullOrWhiteSpace(bearer))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json; charset=utf-8";
        return ((int)response.StatusCode, body, contentType);
    }

    private string Bearer(string? authorization)
    {
        var header = (authorization ?? "").Trim();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return header["Bearer ".Length..].Trim();
        return _token;
    }

    private static string NormalizeQuery(string? query)
    {
        var value = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(value))
            return "";
        return value.StartsWith('?') ? value : "?" + value;
    }
}
