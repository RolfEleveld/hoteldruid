using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared;

/// <summary>Result of generating a country-specific structured e-invoice file.</summary>
public record EInvoiceDocumentResult(
    string FormatId,
    string FileName,
    string ContentType,
    string Xml);

/// <summary>Result of a transmission attempt (dry-run when live transmission is parked).</summary>
public record EInvoiceTransmissionResult(
    bool Transmitted,
    bool DryRun,
    string Status,
    string? TransmissionId,
    string? Message);

/// <summary>
/// Extension point for country-specific e-invoice add-ons (e.g. Italian FatturaPA).
/// Core billing builds and runs without any add-on installed; an add-on stays inactive
/// until enabled in configuration with its required fiscal registration numbers.
/// </summary>
/// <summary>An optional extra line contributed by an active country add-on when an invoice is issued.</summary>
public record EInvoiceAdditionalLine(
    string Description,
    decimal Amount,
    string TaxCategory,
    string? ExemptionReason = null);

public interface IEInvoiceFormat
{
    string FormatId { get; }
    string DisplayName { get; }
    bool IsActive(SystemConfiguration config);
    string? ValidateConfiguration(SystemConfiguration config);
    EInvoiceDocumentResult Generate(BillingDocumentDto document, SystemConfiguration config, string? progressiveId = null);
    /// <summary>Optional statutory surcharge/fee lines contributed by this active add-on on invoice issue. Inactive add-ons return none.</summary>
    IReadOnlyList<EInvoiceAdditionalLine> GetAdditionalInvoiceLines(BillingDocumentDto document, SystemConfiguration config)
        => Array.Empty<EInvoiceAdditionalLine>();
}

/// <summary>Extension point for e-invoice transmission channels (e.g. Italian SDI).</summary>
public interface IEInvoiceTransmissionService
{
    string FormatId { get; }
    bool IsLiveTransmissionEnabled(SystemConfiguration config);
    Task<EInvoiceTransmissionResult> TransmitAsync(EInvoiceDocumentResult document, SystemConfiguration config, CancellationToken cancellationToken = default);
}

/// <summary>Configuration for the optional Italian FatturaPA e-invoicing add-on. Disabled by default.</summary>
public record FatturaPaSettingsDto(
    bool Enabled = false,
    string? PartitaIva = null,
    string? SdiRegistrationId = null,
    string? RegimeFiscale = "RF01",
    string? CodiceFiscale = null,
    bool DryRunOnly = true,
    bool ApplyVirtualBollo = true,
    bool RechargeBolloToCustomer = false);

/// <summary>
/// Registration gate for the optional Italian FatturaPA add-on. Lives in Shared so core can refuse
/// an invalid activation without loading the add-on assembly.
/// </summary>
public static class FatturaPaRegistration
{
    private static readonly HashSet<string> ValidRegimes = new(StringComparer.Ordinal)
    {
        "RF01", "RF02", "RF04", "RF05", "RF06", "RF07", "RF08", "RF09", "RF10",
        "RF11", "RF12", "RF13", "RF14", "RF15", "RF16", "RF17", "RF18", "RF19"
    };

    /// <summary>Validates an 11-digit Italian Partita IVA including its control digit.</summary>
    public static bool IsValidItalianPartitaIva(string? raw)
    {
        var piva = StripCountryPrefix(raw);
        if (piva.Length != 11 || !piva.All(char.IsAsciiDigit) || piva == "00000000000")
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
        return clean.Length == 7 && clean.All(char.IsAsciiLetterOrDigit) && clean != "0000000";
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

    /// <summary>True when the add-on is switched on and carries a valid registration.</summary>
    public static bool IsEnabledWithValidRegistration(FatturaPaSettingsDto? settings)
        => settings is { Enabled: true } && ValidateSettings(settings) is null;

    /// <summary>Returns null when the settings activate the add-on validly, otherwise the reason.</summary>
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

    /// <summary>
    /// Checks a configuration about to be saved. Returns null when acceptable; otherwise a clear
    /// validation error. A disabled add-on may keep incomplete registration details.
    /// </summary>
    public static string? ValidateActivation(FatturaPaSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return null;
        var error = ValidateSettings(settings);
        return error is null ? null : "FatturaPA add-on cannot be enabled: " + error;
    }
}
