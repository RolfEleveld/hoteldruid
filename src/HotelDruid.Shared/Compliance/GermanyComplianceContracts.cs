using System.Text.RegularExpressions;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

public sealed class GermanyComplianceSettingsDto
{
    public bool Enabled { get; set; }
    public GermanyMeldescheinSettingsDto? Meldeschein { get; set; }
    public GermanyBeherbergungsstatistikSettingsDto? Beherbergungsstatistik { get; set; }
    public GermanyEInvoiceSettingsDto? EInvoice { get; set; }
    public GermanyCityTaxSettingsDto? CityTax { get; set; }
}

public sealed class GermanyMeldescheinSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Name of the accommodation establishment shown on the Meldeschein register (§ 30 BMG).</summary>
    public string? AccommodationName { get; set; }
    /// <summary>Whether electronic Meldeschein procedures (§ 29 Abs. 5 BMG: SCA card payment or eID) are enabled.</summary>
    public bool ElectronicProcedureEnabled { get; set; }
    /// <summary>Optional name of the competent local registration authority (Meldebehörde).</summary>
    public string? LocalAuthorityName { get; set; }
}

public sealed class GermanyBeherbergungsstatistikSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Pluggable channel id. Defaults to "estatistik-core" (DATML-RAW XML).</summary>
    public string? Channel { get; set; } = "estatistik-core";
    /// <summary>Reporting number (Berichtsnummer / Identnummer) assigned by the Landesamt für Statistik.</summary>
    public string? ReportingNumber { get; set; }
    /// <summary>2-letter German federal state code (Bundesland, e.g. BE, BY, HH, NI, NW, BW).</summary>
    public string? StateCode { get; set; }
    /// <summary>Optional override for total offered beds (BeherbStatG § 3 threshold: >= 10 beds).</summary>
    public int? TotalBeds { get; set; }
    /// <summary>Optional override for total offered rooms (BeherbStatG § 4 Nr. 4–5; >= 25 rooms reports room-days).</summary>
    public int? TotalRooms { get; set; }
}

public sealed class GermanyEInvoiceSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>German VAT ID (USt-IdNr., e.g. DE123456789).</summary>
    public string? VatId { get; set; }
    /// <summary>Optional German tax number (Steuernummer).</summary>
    public string? TaxNumber { get; set; }
    /// <summary>Preferred EN 16931 profile: "xrechnung-cii" (default) or "zugferd-en16931".</summary>
    public string? Profile { get; set; } = "xrechnung-cii";
    /// <summary>Optional default Leitweg-ID / BuyerReference (BT-10, mandatory for XRechnung BR-DE-15).</summary>
    public string? DefaultLeitwegId { get; set; }
    /// <summary>Seller contact person or department name (BG-6 / BT-41, mandatory for XRechnung BR-DE-5).</summary>
    public string? SellerContactName { get; set; }
    /// <summary>Seller contact phone number (BG-6 / BT-42, mandatory for XRechnung BR-DE-6).</summary>
    public string? SellerContactPhone { get; set; }
    /// <summary>Seller contact email address (BG-6 / BT-43, mandatory for XRechnung BR-DE-7 and BT-34).</summary>
    public string? SellerContactEmail { get; set; }
    /// <summary>Seller IBAN for SEPA credit transfer payment means (BG-16 / BT-84, XRechnung BR-DE-23).</summary>
    public string? SellerIban { get; set; }
    /// <summary>Default payment terms description (BT-20, XRechnung BR-DE-1).</summary>
    public string? PaymentTerms { get; set; }
}

public sealed class GermanyCityTaxSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Municipal profile: "berlin", "hamburg", "custom", or "kurtaxe".</summary>
    public string? MunicipalityProfile { get; set; } = "berlin";
    /// <summary>Name of the municipality levying Übernachtungssteuer / Bettensteuer / Kurtaxe.</summary>
    public string? MunicipalityName { get; set; }
    /// <summary>Municipal tax number / Steuernummer / Kassenzeichen.</summary>
    public string? TaxNumber { get; set; }
    /// <summary>Reporting cadence: "quarterly" (Berlin/Hamburg default) or "monthly".</summary>
    public string? ReportingPeriod { get; set; } = "quarterly";
    /// <summary>Optional municipal tax rate percentage (e.g. 7.5 for Berlin since 1 Jan 2025).</summary>
    public decimal? TaxRatePercent { get; set; }
}

/// <summary>
/// Pure validation helpers for the Germany compliance pack settings so core can check activation
/// without loading the optional HotelDruid.Compliance.Germany assembly.
/// </summary>
public static partial class GermanyComplianceRegistration
{
    public const string CountryCode = "DE";
    public const string PackId = "compliance-de";
    public const string MeldescheinObligationId = "meldeschein";
    public const string BeherbergungsstatistikObligationId = "beherbergungsstatistik";
    public const string EInvoiceObligationId = "einvoice-de";
    public const string CityTaxObligationId = "city-tax-de";

    private static readonly HashSet<string> ValidStateCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "BW", "BY", "BE", "BB", "HB", "HH", "HE", "MV", "NI", "NW", "RP", "SL", "SN", "ST", "SH", "TH"
    };

    private static readonly HashSet<string> ValidCityTaxProfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "berlin", "hamburg", "custom", "kurtaxe"
    };

    public static bool IsPackEnabled(SystemConfiguration? config)
        => config is not null
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase)
           && config.Compliance?.Germany?.Enabled == true;

    public static string? ValidateSettings(string? countryCode, GermanyComplianceSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return null;

        if (!string.Equals(countryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase))
            return "Germany compliance pack requires SystemConfiguration.CountryCode to be 'DE'.";

        if (settings.Meldeschein?.Enabled == true)
        {
            var err = ValidateMeldeschein(settings.Meldeschein);
            if (err is not null) return err;
        }

        if (settings.Beherbergungsstatistik?.Enabled == true)
        {
            var err = ValidateBeherbergungsstatistik(settings.Beherbergungsstatistik);
            if (err is not null) return err;
        }

        if (settings.EInvoice?.Enabled == true)
        {
            var err = ValidateEInvoice(settings.EInvoice);
            if (err is not null) return err;
        }

        if (settings.CityTax?.Enabled == true)
        {
            var err = ValidateCityTax(settings.CityTax);
            if (err is not null) return err;
        }

        return null;
    }

    public static string? ValidateMeldeschein(GermanyMeldescheinSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "German Meldeschein obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.AccommodationName))
            return "Meldeschein requires AccommodationName (Name der Beherbergungsstätte).";
        return null;
    }

    public static string? ValidateBeherbergungsstatistik(GermanyBeherbergungsstatistikSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "Beherbergungsstatistik obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.ReportingNumber))
            return "Beherbergungsstatistik requires a ReportingNumber (Berichtsnummer / Identnummer).";
        var state = settings.StateCode?.Trim();
        if (string.IsNullOrWhiteSpace(state) || !ValidStateCodes.Contains(state))
            return "Beherbergungsstatistik requires a valid 2-letter German Bundesland StateCode (e.g. BE, BY, HH, NI, NW, BW).";
        if (settings.TotalBeds is < 0 || settings.TotalRooms is < 0)
            return "Beherbergungsstatistik TotalBeds and TotalRooms cannot be negative.";
        return null;
    }

    public static string? ValidateEInvoice(GermanyEInvoiceSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "German E-Rechnung (XRechnung/ZUGFeRD) obligation is disabled.";
        var hasVat = !string.IsNullOrWhiteSpace(settings.VatId);
        var hasTax = !string.IsNullOrWhiteSpace(settings.TaxNumber);
        if (!hasVat && !hasTax)
            return "German E-Rechnung requires a VatId (USt-IdNr., e.g. DE123456789) or TaxNumber (Steuernummer).";
        if (hasVat && !GermanVatRegex().IsMatch(settings.VatId!.Trim()))
            return "German VatId (USt-IdNr.) must match 'DE' followed by 9 digits (e.g. DE123456789).";
        var profile = (settings.Profile ?? "xrechnung-cii").Trim().ToLowerInvariant();
        if (profile is not ("xrechnung-cii" or "zugferd-en16931"))
            return "German E-Rechnung Profile must be 'xrechnung-cii' or 'zugferd-en16931'.";
        return null;
    }

    public static string? ValidateCityTax(GermanyCityTaxSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "German municipal city tax obligation is disabled.";
        var profile = (settings.MunicipalityProfile ?? "berlin").Trim().ToLowerInvariant();
        if (!ValidCityTaxProfiles.Contains(profile))
            return "MunicipalityProfile must be 'berlin', 'hamburg', 'custom', or 'kurtaxe'.";
        if (string.IsNullOrWhiteSpace(settings.MunicipalityName))
            return "Municipal city tax requires MunicipalityName.";
        if (string.IsNullOrWhiteSpace(settings.TaxNumber))
            return "Municipal city tax requires TaxNumber (Steuernummer / Kassenzeichen).";
        var period = (settings.ReportingPeriod ?? "quarterly").Trim().ToLowerInvariant();
        if (period is not ("quarterly" or "monthly"))
            return "ReportingPeriod must be 'quarterly' or 'monthly'.";
        if (settings.TaxRatePercent is < 0m or > 100m)
            return "TaxRatePercent must be between 0 and 100.";
        return null;
    }

    [GeneratedRegex(@"^DE\d{9}$", RegexOptions.IgnoreCase)]
    private static partial Regex GermanVatRegex();
}
