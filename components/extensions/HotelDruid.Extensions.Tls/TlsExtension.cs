using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Extensions.Tls;

public sealed record TlsReport(
    bool Https,
    bool Tls13,
    bool Proxy,
    bool LocalhostSetup);

/// <summary>
/// TLS extension. It depends on secure storage. The hotel can validate the
/// local TLS setup. Browser certificate trust is a separate hotel step.
/// </summary>
public static class TlsExtension
{
    public static TlsReport Inspect(HttpContext? context)
    {
        if (context is null)
            return new TlsReport(false, false, false, false);

        var proxy = string.Equals(context.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Environment.GetEnvironmentVariable("HOTELDRUID_TRUST_PROXY"), "true", StringComparison.OrdinalIgnoreCase);
        var https = context.Request.IsHttps || proxy;
        var feature = context.Features.Get<ITlsHandshakeFeature>();
        var tls13 = feature?.Protocol == SslProtocols.Tls13;
        var localhost = IsLocalhost(context) && https && (tls13 || proxy);
        return new TlsReport(https, tls13 || proxy, proxy, localhost);
    }

    public static bool AllowsPublicPath(HttpContext context)
    {
        var report = Inspect(context);
        return report.Https && report.Tls13;
    }

    /// <summary>
    /// Opens the local HTTPS address and checks that the handshake is TLS 1.3.
    /// Certificate trust in a browser is not part of this check.
    /// </summary>
    public static async Task<(bool Ok, string? Error)> ValidateLocalhostAsync(Uri address, CancellationToken cancellationToken = default)
    {
        if (!address.IsLoopback && !string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            return (false, "localhost-required");
        if (!string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return (false, "tls-required");

        using var handler = new HttpClientHandler
        {
            SslProtocols = SslProtocols.Tls13,
            ServerCertificateCustomValidationCallback = static (_, _, _, _) => true
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await client.GetAsync(address, cancellationToken);
            return response.IsSuccessStatusCode || (int)response.StatusCode < 500
                ? (true, null)
                : (false, "tls-setup-failed");
        }
        catch (Exception ex) when (ex is HttpRequestException or AuthenticationException or IOException)
        {
            return (false, "tls-setup-failed");
        }
    }

    public static X509Certificate2 CreateLocalhostCertificate()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    private static bool IsLocalhost(HttpContext context)
    {
        var host = context.Request.Host.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        var address = context.Connection.LocalIpAddress;
        return address is not null && System.Net.IPAddress.IsLoopback(address);
    }
}
