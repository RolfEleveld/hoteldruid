using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HotelDruid.Channels.OtaXml;

/// <summary>
/// Shared OTA 2003/05 helpers. Booking.com and Google both use this component.
/// A custom connector can use the same escape, stamp, money, and hash rules.
/// </summary>
public static class OtaXmlCodec
{
    public const string Namespace = "http://www.opentravel.org/OTA/2003/05";
    public const int MaxMessageBytes = 5 * 1024 * 1024;

    public static string Escape(string? value)
        => System.Security.SecurityElement.Escape(value ?? "") ?? "";

    public static string Stamp(DateTimeOffset now)
        => now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public static string Money(double amount)
        => amount.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Hash(string canonical)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
}
