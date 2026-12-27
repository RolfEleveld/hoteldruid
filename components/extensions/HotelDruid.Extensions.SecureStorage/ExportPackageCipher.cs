using System.Security.Cryptography;
using System.Text;

namespace HotelDruid.Extensions.SecureStorage;

/// <summary>
/// Export packages use a key that is separate from the folder storage keys.
/// HDENC2 stores the salt in the clear so restore can derive the package key.
/// </summary>
public static class ExportPackageCipher
{
    public const string Magic = "HDENC2";
    public const int SaltLength = 16;

    public static bool IsEnvelope(ReadOnlySpan<byte> bytes)
        => bytes.Length >= Magic.Length && Encoding.ASCII.GetString(bytes[..Magic.Length]) == Magic;

    public static byte[] ReadSalt(byte[] packed)
    {
        if (!IsEnvelope(packed) || packed.Length < Magic.Length + SaltLength)
            throw new CryptographicException("The export package has no salt.");
        return packed.AsSpan(Magic.Length, SaltLength).ToArray();
    }

    public static byte[] Protect(byte[] exportKey, byte[] plain, byte[] salt)
    {
        if (exportKey.Length != 32)
            throw new CryptographicException("The export key must be 32 bytes.");
        if (salt.Length != SaltLength)
            throw new CryptographicException("The export salt must be 16 bytes.");

        var packageKey = Derive(exportKey, salt);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(packageKey, 16);
        aes.Encrypt(nonce, plain, cipher, tag);

        var magic = Encoding.ASCII.GetBytes(Magic);
        var packed = new byte[magic.Length + salt.Length + nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(magic, 0, packed, 0, magic.Length);
        Buffer.BlockCopy(salt, 0, packed, magic.Length, salt.Length);
        Buffer.BlockCopy(nonce, 0, packed, magic.Length + salt.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, packed, magic.Length + salt.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, packed, magic.Length + salt.Length + nonce.Length + tag.Length, cipher.Length);
        return packed;
    }

    public static byte[] Unprotect(byte[] exportKey, byte[] packed)
    {
        if (!IsEnvelope(packed))
            throw new CryptographicException("The file is not a HotelDruid export envelope.");
        var salt = packed.AsSpan(Magic.Length, SaltLength);
        var nonce = packed.AsSpan(Magic.Length + SaltLength, 12);
        var tag = packed.AsSpan(Magic.Length + SaltLength + 12, 16);
        var cipher = packed.AsSpan(Magic.Length + SaltLength + 28);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(Derive(exportKey, salt.ToArray()), 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    public static string Hash(byte[] packed)
        => Convert.ToHexString(SHA256.HashData(packed)).ToLowerInvariant();

    public static string SaltText(byte[] salt)
        => Convert.ToHexString(salt).ToLowerInvariant();

    private static byte[] Derive(byte[] exportKey, byte[] salt)
        => HKDF.DeriveKey(HashAlgorithmName.SHA256, exportKey, 32, salt, Encoding.UTF8.GetBytes("hoteldruid-export"));
}
