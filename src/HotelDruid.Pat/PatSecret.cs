using System.Security.Cryptography;
using System.Text;

namespace HotelDruid.Pat;

public static class PatSecret
{
    public const string Prefix = "hdpat_";

    /// <summary>
    /// A random secret. The user account is not part of the string.
    /// </summary>
    public static string Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Prefix + Base64Url(bytes);
    }

    public static string Hash(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static bool LooksLikeJwt(string value)
    {
        var parts = value.Split('.');
        return parts.Length == 3 && parts.All(part => part.Length > 0);
    }

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
