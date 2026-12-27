using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HotelDruid.Channels;

/// <summary>
/// Hybrid RSA-OAEP-SHA256 wrapping of an AES-GCM key, so a pending request of
/// any size encrypts with the hotel public key. The private key stays at the hotel.
/// </summary>
public static class ChannelHostCrypto
{
    public const string Algorithm = "RSA-OAEP-SHA256+A256GCM";

    public static ChannelHostEncryptedBlob Encrypt(string publicKeyPem, object payload)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(payload, ChannelHostJson.Options);
        var aesKey = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(aesKey, 16))
            aes.Encrypt(nonce, plain, ciphertext, tag);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKeyPem);
        var wrapped = rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256);
        CryptographicOperations.ZeroMemory(aesKey);
        CryptographicOperations.ZeroMemory(plain);

        return new ChannelHostEncryptedBlob
        {
            Alg = Algorithm,
            WrappedKey = Convert.ToBase64String(wrapped),
            Nonce = Convert.ToBase64String(nonce),
            Ciphertext = Convert.ToBase64String(ciphertext),
            Tag = Convert.ToBase64String(tag)
        };
    }

    public static T Decrypt<T>(string privateKeyPem, ChannelHostEncryptedBlob blob)
    {
        var plain = DecryptBytes(privateKeyPem, blob);
        try
        {
            return JsonSerializer.Deserialize<T>(plain, ChannelHostJson.Options)
                ?? throw new CryptographicException("empty-payload");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static byte[] DecryptBytes(string privateKeyPem, ChannelHostEncryptedBlob blob)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        var aesKey = rsa.Decrypt(Convert.FromBase64String(blob.WrappedKey), RSAEncryptionPadding.OaepSHA256);
        try
        {
            var nonce = Convert.FromBase64String(blob.Nonce);
            var ciphertext = Convert.FromBase64String(blob.Ciphertext);
            var tag = Convert.FromBase64String(blob.Tag);
            var plain = new byte[ciphertext.Length];
            using var aes = new AesGcm(aesKey, 16);
            aes.Decrypt(nonce, ciphertext, tag, plain);
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    public static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
