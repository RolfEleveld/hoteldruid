using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HotelDruid.Shared;

/// <summary>
/// The only placeholder allowed in privacy data: the identity that replaces a guest after a GDPR erasure request.
/// Stored in a canonical form and translated when the desk displays it.
/// </summary>
public static class AnonymousGuest
{
    public const string Label = "Anonymous guest";
    private static readonly Regex Marker = new(@"Anonymous guest \((ANON-[A-F0-9]{8})\)", RegexOptions.CultureInvariant);
    private static readonly Regex Exact = new(@"^Anonymous guest \(ANON-[A-F0-9]{8}\)$", RegexOptions.CultureInvariant);
    public static string Reference(string stableId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("hoteldruid-anonymous-guest:" + stableId));
        return "ANON-" + Convert.ToHexString(hash.AsSpan(0, 4));
    }

    public static string Format(string reference) => $"{Label} ({reference})";

    public static bool IsMarker(string? value) => value is not null && Exact.IsMatch(value);

    public static string? OtherwisePersonal(string? value) => IsMarker(value) ? null : value;

    public static string LocalizedLabel(string? language)
        => (language ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName).ToLowerInvariant() switch
        {
            var l when l.StartsWith("de", StringComparison.Ordinal) => "Anonymer Gast",
            var l when l.StartsWith("es", StringComparison.Ordinal) => "Huésped anónimo",
            var l when l.StartsWith("it", StringComparison.Ordinal) => "Ospite anonimo",
            _ => Label
        };

    public static string Localize(string value, string? language = null)
    {
        if (!value.Contains(Label, StringComparison.Ordinal))
            return value;
        var label = LocalizedLabel(language);
        return label == Label ? value : Marker.Replace(value, m => $"{label} ({m.Groups[1].Value})");
    }

    public static bool MatchesLocalizedSearch(string? value, string? query)
        => IsMarker(value) && !string.IsNullOrEmpty(query)
           && new[] { "de", "es", "it" }.Any(language => Localize(value!, language).Contains(query, StringComparison.OrdinalIgnoreCase));
}
