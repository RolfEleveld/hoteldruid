using System.Security.Cryptography;
using System.Text;

namespace HotelDruid.Extensions.SecureStorage;

/// <summary>
/// AES-256-GCM envelope for hotel files and export packages.
/// The storage key lives outside the data folder.
/// </summary>
public sealed class SecurePathCipher
{
    public const string Magic = "HDENC1";
    private readonly byte[] _key;

    public SecurePathCipher(byte[] key)
    {
        if (key.Length != 32)
            throw new ArgumentException("The storage key must be 32 bytes.", nameof(key));
        _key = key;
    }

    public bool EncryptWrites { get; set; }

    public static bool IsEnvelope(ReadOnlySpan<byte> bytes)
        => bytes.Length >= Magic.Length && Encoding.ASCII.GetString(bytes[..Magic.Length]) == Magic;

    public string ProtectText(string plain)
        => Convert.ToBase64String(Protect(Encoding.UTF8.GetBytes(plain)));

    public string UnprotectText(string stored)
    {
        var bytes = Convert.FromBase64String(stored);
        return Encoding.UTF8.GetString(Unprotect(bytes));
    }

    public byte[] Protect(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        var magic = Encoding.ASCII.GetBytes(Magic);
        var packed = new byte[magic.Length + nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(magic, 0, packed, 0, magic.Length);
        Buffer.BlockCopy(nonce, 0, packed, magic.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, packed, magic.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, packed, magic.Length + nonce.Length + tag.Length, cipher.Length);
        return packed;
    }

    public byte[] Unprotect(byte[] packed)
    {
        if (!IsEnvelope(packed))
            throw new CryptographicException("The file is not a HotelDruid encrypted envelope.");
        var nonce = packed.AsSpan(Magic.Length, 12);
        var tag = packed.AsSpan(Magic.Length + 12, 16);
        var cipher = packed.AsSpan(Magic.Length + 28);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    public string ReadStoredText(string stored)
    {
        if (string.IsNullOrEmpty(stored))
            return stored;
        try
        {
            var bytes = Convert.FromBase64String(stored);
            if (IsEnvelope(bytes))
                return Encoding.UTF8.GetString(Unprotect(bytes));
        }
        catch (FormatException)
        {
        }
        catch (CryptographicException)
        {
            throw;
        }

        return stored;
    }

    public string WriteStoredText(string plain)
        => EncryptWrites ? ProtectText(plain) : plain;
}
