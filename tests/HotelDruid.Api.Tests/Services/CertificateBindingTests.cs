using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HotelDruid.Api.Services;

namespace HotelDruid.Api.Tests.Services;

public class CertificateBindingTests
{
    [Fact]
    public void Loads_a_pfx_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hd-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pfx = Path.Combine(dir, "desk.pfx");
        try
        {
            using var created = CreateSelfSigned();
            File.WriteAllBytes(pfx, created.Export(X509ContentType.Pfx, "secret"));
            var loaded = CertificateBinding.LoadFromFile(pfx, null, "secret");
            Assert.NotNull(loaded);
            Assert.True(loaded!.HasPrivateKey);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Loads_a_pfx_even_when_a_key_path_is_also_set()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hd-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pfx = Path.Combine(dir, "desk.pfx");
        var keyPath = Path.Combine(dir, "desk.key");
        try
        {
            using var created = CreateSelfSigned();
            File.WriteAllBytes(pfx, created.Export(X509ContentType.Pfx, "secret"));
            File.WriteAllText(keyPath, "not-a-pem-key");
            var loaded = CertificateBinding.LoadFromFile(pfx, keyPath, "secret");
            Assert.NotNull(loaded);
            Assert.True(loaded!.HasPrivateKey);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Loads_a_pem_certificate_and_key()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hd-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var certPath = Path.Combine(dir, "desk.crt");
        var keyPath = Path.Combine(dir, "desk.key");
        try
        {
            using var created = CreateSelfSigned();
            File.WriteAllText(certPath, created.ExportCertificatePem());
            using var rsa = created.GetRSAPrivateKey();
            File.WriteAllText(keyPath, rsa!.ExportPkcs8PrivateKeyPem());
            var loaded = CertificateBinding.LoadFromFile(certPath, keyPath, null);
            Assert.NotNull(loaded);
            Assert.True(loaded!.HasPrivateKey);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static X509Certificate2 CreateSelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return X509CertificateLoader.LoadPkcs12(
            cert.Export(X509ContentType.Pfx),
            null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }
}
