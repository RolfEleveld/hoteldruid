using System.Text.Json;

namespace HotelDruid.Api.Services;

public interface IIdentityFrontProbe
{
    Task<IdentityFrontStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Whether Keycloak is configured as the identity front and whether this API can reach it.
/// The hotel application does not store a second login directory.
/// </summary>
public sealed record IdentityFrontStatus(
    bool Configured,
    bool Reachable,
    bool IsFront,
    string? Provider,
    string? Issuer,
    string? Realm,
    string? AdminConsoleUrl,
    string? AccountUrl,
    string? BrowserIssuer);

public sealed class IdentityFrontProbe : IIdentityFrontProbe
{
    private readonly IConfiguration _configuration;
    private readonly HttpClient _http;

    public IdentityFrontProbe(IConfiguration configuration, HttpClient http)
    {
        _configuration = configuration;
        _http = http;
    }

    public async Task<IdentityFrontStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var provider = _configuration["Identity:Provider"]?.Trim();
        var issuer = TryAbsoluteHttp(_configuration["Identity:Issuer"]);
        var browser = TryAbsoluteHttp(_configuration["Identity:BrowserIssuer"]) ?? issuer;
        var admin = TryAbsoluteHttp(_configuration["Identity:AdminConsoleUrl"]);
        var reportedProvider = string.IsNullOrWhiteSpace(provider) ? null : provider;
        var browserIssuer = browser?.ToString();
        var windows = DeskAccessGate.WindowsEnforced(_configuration);
        var oidc = DeskAccessGate.IsOidcProvider(provider) && issuer is not null;
        var configured = windows || oidc;

        if (!configured)
            return new IdentityFrontStatus(false, false, false, reportedProvider, issuer?.ToString(), null, admin?.ToString(), null, browserIssuer);

        if (windows && !oidc)
            return new IdentityFrontStatus(true, true, true, "windows", CallerIdentityReader.WindowsIssuer, null, null, null, null);

        var realm = RealmFromIssuer(issuer!);
        var account = AccountUrl(admin, realm);
        var frontName = string.IsNullOrWhiteSpace(provider) ? "oidc" : provider!.Trim().ToLowerInvariant();
        try
        {
            var discovery = new Uri(issuer!.ToString().TrimEnd('/') + "/.well-known/openid-configuration");
            using var response = await _http.GetAsync(discovery, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new IdentityFrontStatus(true, false, false, frontName, issuer!.ToString(), realm, admin?.ToString(), account, browserIssuer);

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var reachable = document.RootElement.TryGetProperty("issuer", out var issuerElement)
                && issuerElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(issuerElement.GetString());
            return new IdentityFrontStatus(true, reachable, reachable, frontName, issuer!.ToString(), realm, admin?.ToString(), account, browserIssuer);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new IdentityFrontStatus(true, false, false, frontName, issuer!.ToString(), realm, admin?.ToString(), account, browserIssuer);
        }
    }

    private static Uri? TryAbsoluteHttp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!Uri.TryCreate(value.Trim().TrimEnd('/'), UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;
        return uri;
    }

    /// <summary>
    /// The account page a browser can open. Derived from the admin console address,
    /// which is the public host. The issuer the API probes may be a private network name.
    /// </summary>
    private static string? AccountUrl(Uri? admin, string? realm)
    {
        if (admin is null || string.IsNullOrWhiteSpace(realm))
            return null;

        var builder = new UriBuilder(admin)
        {
            Path = $"/realms/{Uri.EscapeDataString(realm)}/account",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri.ToString().TrimEnd('/');
    }

    private static string? RealmFromIssuer(Uri issuer)
    {
        var parts = issuer.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (string.Equals(parts[i], "realms", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(parts[i + 1]);
        }

        return null;
    }
}
