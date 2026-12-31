using System.Text.RegularExpressions;
using HotelDruid.Shared;

namespace HotelDruid.Billing.FatturaPA;

public static partial class FatturaPaValidator
{
    [GeneratedRegex(@"^[A-Z0-9]{6,7}$")]
    private static partial Regex SixOrSevenAlnum();

    [GeneratedRegex(@"^[A-Z0-9]{5}$")]
    private static partial Regex FiveAlnum();

    /// <summary>Validates an 11-digit Italian Partita IVA including its control digit.</summary>
    public static bool IsValidItalianPartitaIva(string? raw)
        => FatturaPaRegistration.IsValidItalianPartitaIva(raw);

    /// <summary>Validates an SDI transmission registration / channel ID (7 alphanumeric chars, non-zero).</summary>
    public static bool IsValidSdiRegistrationId(string? raw)
        => FatturaPaRegistration.IsValidSdiRegistrationId(raw);

    public static bool IsValidCodiceDestinatario(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return SixOrSevenAlnum().IsMatch(raw.Trim().ToUpperInvariant());
    }

    public static bool IsValidRegimeFiscale(string? raw)
        => FatturaPaRegistration.IsValidRegimeFiscale(raw);

    public static string StripCountryPrefix(string? vat)
        => FatturaPaRegistration.StripCountryPrefix(vat);

    public static string FormatProgressive(string? progressiveId)
    {
        var raw = string.IsNullOrWhiteSpace(progressiveId) ? "00001" : progressiveId.Trim().ToUpperInvariant();
        var filtered = new string(raw.Where(char.IsLetterOrDigit).ToArray());
        if (filtered.Length == 0) filtered = "00001";
        if (filtered.Length > 5) filtered = filtered[^5..];
        var padded = filtered.PadLeft(5, '0');
        return FiveAlnum().IsMatch(padded) ? padded : "00001";
    }

    public static string? ValidateSettings(FatturaPaSettingsDto? settings)
        => FatturaPaRegistration.ValidateSettings(settings);
}
