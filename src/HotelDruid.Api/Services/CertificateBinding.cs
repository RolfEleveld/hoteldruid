using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace HotelDruid.Api.Services;

/// <summary>
/// Loads the desk certificate and applies it through HTTPS defaults so Kestrel
/// keeps the ports from ASPNETCORE_URLS or --urls.
/// </summary>
public static class CertificateBinding
{
    public static X509Certificate2? Load(out string source)
    {
        source = "none";

        if (OperatingSystem.IsWindows())
        {
            var thumbprint = Environment.GetEnvironmentVariable("ASPNETCORE_Kestrel__Certificates__Default__Thumbprint");
            thumbprint = thumbprint?.Replace(" ", "", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(thumbprint))
            {
                var fromStore = LoadFromWindowsStore(thumbprint);
                if (fromStore is not null)
                {
                    source = "windows-store";
                    return fromStore;
                }
            }
        }
        else
        {
            var thumbprint = Environment.GetEnvironmentVariable("ASPNETCORE_Kestrel__Certificates__Default__Thumbprint");
            if (!string.IsNullOrWhiteSpace(thumbprint))
                Console.WriteLine("Linux does not use the Windows certificate store. Set a certificate file instead.");
        }

        var path = FirstNonEmpty(
            Environment.GetEnvironmentVariable("HOTELDRUID_CERT_PATH"),
            Environment.GetEnvironmentVariable("ASPNETCORE_Kestrel__Certificates__Default__Path"));
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var keyPath = FirstNonEmpty(
            Environment.GetEnvironmentVariable("HOTELDRUID_CERT_KEY_PATH"),
            Environment.GetEnvironmentVariable("ASPNETCORE_Kestrel__Certificates__Default__KeyPath"));
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pfx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".p12", StringComparison.OrdinalIgnoreCase))
            keyPath = null;
        var password = FirstNonEmpty(
            Environment.GetEnvironmentVariable("HOTELDRUID_CERT_PASSWORD"),
            Environment.GetEnvironmentVariable("ASPNETCORE_Kestrel__Certificates__Default__Password"));

        var fromFile = LoadFromFile(path, keyPath, password);
        if (fromFile is not null)
            source = string.IsNullOrWhiteSpace(keyPath) ? "certificate-file" : "certificate-pem";
        return fromFile;
    }

    public static void ApplyHttpsDefaults(WebApplicationBuilder builder, X509Certificate2 certificate)
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ConfigureHttpsDefaults(https =>
            {
                https.ServerCertificate = certificate;
            });
        });
    }

    // Windows refuses to export a key that was loaded without these flags.
    // Kestrel and the certificate tests both need that export.
    private const X509KeyStorageFlags KeyFlags =
        X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet;

    public static X509Certificate2? LoadFromFile(string path, string? keyPath, string? password)
    {
        try
        {
            if (!File.Exists(path))
            {
                Console.WriteLine($"Certificate file {path} was not found.");
                return null;
            }

            X509Certificate2 cert;
            var extension = Path.GetExtension(path);
            var pkcs12 = extension.Equals(".pfx", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".p12", StringComparison.OrdinalIgnoreCase);
            if (!pkcs12 && !string.IsNullOrWhiteSpace(keyPath))
            {
                if (!File.Exists(keyPath))
                {
                    Console.WriteLine($"Certificate key file {keyPath} was not found.");
                    return null;
                }

                cert = LoadPemCertificate(path, keyPath);
            }
            else
            {
                if (!pkcs12
                    && (extension.Equals(".pem", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".crt", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".cer", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine("A PEM certificate needs HOTELDRUID_CERT_KEY_PATH or ASPNETCORE_Kestrel__Certificates__Default__KeyPath.");
                    return null;
                }

                cert = string.IsNullOrEmpty(password)
                    ? X509CertificateLoader.LoadPkcs12FromFile(path, null, KeyFlags)
                    : X509CertificateLoader.LoadPkcs12FromFile(path, password, KeyFlags);
            }

            if (!cert.HasPrivateKey)
            {
                Console.WriteLine($"Certificate {path} has no private key.");
                return null;
            }

            // Kestrel on Linux needs a PKCS#12 copy of a PEM certificate.
            if (!pkcs12 && !string.IsNullOrWhiteSpace(keyPath))
            {
                var pfx = cert.Export(X509ContentType.Pfx);
                cert.Dispose();
                cert = X509CertificateLoader.LoadPkcs12(pfx, null, KeyFlags);
            }

            Console.WriteLine($"HTTPS certificate loaded from {path}.");
            return cert;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error loading certificate file {path}: {ex.Message}");
            return null;
        }
    }

    private static X509Certificate2 LoadPemCertificate(string certPath, string keyPath)
    {
        var certPem = File.ReadAllText(certPath);
        var keyPem = File.ReadAllText(keyPath);
        using var publicCert = X509Certificate2.CreateFromPem(certPem);
        using X509Certificate2 paired = PairPemKey(publicCert, keyPem);
        var pfx = paired.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, null, KeyFlags);
    }

    private static X509Certificate2 PairPemKey(X509Certificate2 publicCert, string keyPem)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(keyPem);
            return publicCert.CopyWithPrivateKey(rsa);
        }
        catch (CryptographicException)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(keyPem);
            return publicCert.CopyWithPrivateKey(ecdsa);
        }
    }

    public static X509Certificate2? LoadFromWindowsStore(string certThumbprint)
    {
        try
        {
            X509Certificate2? cert = null;
            using (var store = new X509Store(StoreName.My, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.ReadOnly);
                cert = store.Certificates.Find(X509FindType.FindByThumbprint, certThumbprint, false).OfType<X509Certificate2>().FirstOrDefault();
                store.Close();
            }

            if (cert is null || !cert.HasPrivateKey)
            {
                if (cert is not null && !cert.HasPrivateKey)
                    Console.WriteLine($"Certificate {certThumbprint} found in LocalMachine\\My but has no private key.");

                using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                var certCu = store.Certificates.Find(X509FindType.FindByThumbprint, certThumbprint, false).OfType<X509Certificate2>().FirstOrDefault();
                store.Close();
                if (certCu is not null && certCu.HasPrivateKey)
                {
                    cert = certCu;
                    Console.WriteLine($"Certificate {certThumbprint} found in CurrentUser\\My and will be used.");
                }
            }

            if (cert is not null && cert.HasPrivateKey)
            {
                Console.WriteLine($"HTTPS certificate {certThumbprint} will be used on the configured ports.");
                return cert;
            }

            Console.WriteLine($"Certificate with thumbprint {certThumbprint} not found or has no private key in LocalMachine\\My or CurrentUser\\My.");
            return null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error loading certificate {certThumbprint}: {ex.Message}");
            return null;
        }
    }

    public const string OriginalRemoteIpItem = "HotelDruid.OriginalRemoteIp";

    public static bool IsLoopback(HttpContext context)
    {
        // A reverse proxy on this machine connects from 127.0.0.1. Forwarded client
        // headers mean the caller is not a direct local request, even when
        // HOTELDRUID_TRUST_PROXY is off.
        if (HasForwardedClient(context.Request))
            return false;

        var address = context.Items.TryGetValue(OriginalRemoteIpItem, out var stored)
            ? stored as System.Net.IPAddress
            : context.Connection.RemoteIpAddress;
        // TestServer, Unix sockets, and other local hosts can leave RemoteIpAddress unset.
        // A Unix socket is reachable only on this machine, so a missing address is treated as local.
        if (address is null)
            return true;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return IPAddress.IsLoopback(address);
    }

    public static bool HasForwardedClient(HttpRequest request)
        => HasHeader(request, "X-Forwarded-For")
            || HasHeader(request, "Forwarded")
            || HasHeader(request, "X-Real-IP");

    private static bool HasHeader(HttpRequest request, string name)
        => request.Headers.TryGetValue(name, out var values)
            && values.Any(value => !string.IsNullOrWhiteSpace(value));

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }
}
