using System.Text.RegularExpressions;
using HotelDruid.Shared;

namespace HotelDruid.Billing.FatturaPA;

public static partial class FatturaPaValidator
{
    private static readonly HashSet<string> ValidRegimes = new(StringComparer.Ordinal)
    {
        "RF01", "RF02", "RF04", "RF05", "RF06", "RF07", "RF08", "RF09", "RF10",
        "RF11", "RF12", "RF13", "RF14", "RF15", "RF16", "RF17", "RF18", "RF19"
    };

    [GeneratedRegex(@"^[0-9]{11}$")]
    private static partial Regex ElevenDigits();

    [GeneratedRegex(@"^[A-Z0-9]{7}$")]
    private static partial Regex SevenAlnum();

    [GeneratedRegex(@"^[A-Z0-9]{6,7}$")]
    private static partial Regex SixOrSevenAlnum();

    [GeneratedRegex(@"^[A-Z0-9]{5}$")]
    private static partial Regex FiveAlnum();

    /// <summary>Validates an 11-digit Italian Partita IVA including its control digit.</summary>
    public static bool IsValidItalianPartitaIva(string? raw)
    {
        var piva = StripCountryPrefix(raw);
        if (string.IsNullOrWhiteSpace(piva) || !ElevenDigits().IsMatch(piva) || piva == "00000000000")
            return false;

        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            var digit = piva[i] - '0';
            if ((i % 2) == 0)
            {
                sum += digit;
            }
            else
            {
                var doubled = digit * 2;
                if (doubled > 9) doubled -= 9;
                sum += doubled;
            }
        }
        var expected = (10 - (sum % 10)) % 10;
        return (piva[10] - '0') == expected;
    }

    /// <summary>Validates an SDI transmission registration / channel ID (7 alphanumeric chars, non-zero).</summary>
    public static bool IsValidSdiRegistrationId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().ToUpperInvariant();
        return SevenAlnum().IsMatch(clean) && clean != "0000000";
    }

    public static bool IsValidCodiceDestinatario(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return SixOrSevenAlnum().IsMatch(raw.Trim().ToUpperInvariant());
    }

    public static bool IsValidRegimeFiscale(string? raw)
        => !string.IsNullOrWhiteSpace(raw) && ValidRegimes.Contains(raw.Trim().ToUpperInvariant());

    public static string StripCountryPrefix(string? vat)
    {
        if (string.IsNullOrWhiteSpace(vat)) return "";
        var clean = vat.Trim().Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (clean.StartsWith("IT", StringComparison.Ordinal) && clean.Length == 13)
            return clean[2..];
        return clean;
    }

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
    {
        if (settings is null || !settings.Enabled)
            return "FatturaPA add-on is not enabled.";
        if (!IsValidItalianPartitaIva(settings.PartitaIva))
            return "FatturaPA requires a valid 11-digit Italian Partita IVA.";
        if (!IsValidSdiRegistrationId(settings.SdiRegistrationId))
            return "FatturaPA requires a valid 7-character SDI transmission registration ID.";
        var regime = string.IsNullOrWhiteSpace(settings.RegimeFiscale) ? "RF01" : settings.RegimeFiscale;
        if (!IsValidRegimeFiscale(regime))
            return "FatturaPA RegimeFiscale must be a valid Agenzia delle Entrate code (RF01..RF19).";
        return null;
    }
}
