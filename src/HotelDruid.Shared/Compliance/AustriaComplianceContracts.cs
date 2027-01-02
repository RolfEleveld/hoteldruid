using System.Text.RegularExpressions;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

public sealed class AustriaComplianceSettings
{
    public bool Enabled { get; set; }
    public AustriaGaesteverzeichnisSettings? Gaesteverzeichnis { get; set; }
    public AustriaBeherbergungsstatistikSettings? Beherbergungsstatistik { get; set; }
    public AustriaEInvoiceSettings? EInvoice { get; set; }
    public AustriaRksvSettings? Rksv { get; set; }
    public AustriaOrtstaxeSettings? Ortstaxe { get; set; }
}

public sealed class AustriaGaesteverzeichnisSettings
{
    public bool Enabled { get; set; }
    /// <summary>5-digit Austrian Gemeindekennzahl (e.g. 90001 Wien, 70101 Innsbruck, 50101 Salzburg).</summary>
    public string? MunicipalityCode { get; set; }
    /// <summary>Name of the accommodation establishment (§ 10 MeldeG).</summary>
    public string? AccommodationName { get; set; }
    /// <summary>Whether electronic Gästeverzeichnis (§ 10 Abs. 1 MeldeG) is active.</summary>
    public bool ElectronicRegisterEnabled { get; set; } = true;
}

public sealed class AustriaBeherbergungsstatistikSettings
{
    public bool Enabled { get; set; }
    /// <summary>5-digit Gemeindekennzahl for municipality / Statistik Austria eQuest-Web reporting.</summary>
    public string? MunicipalityCode { get; set; }
    /// <summary>Establishment identifier (Betriebsnummer / Objektnummer).</summary>
    public string? EstablishmentCode { get; set; }
    /// <summary>Total offered rooms.</summary>
    public int AvailableRooms { get; set; }
    /// <summary>Total offered beds (Betten).</summary>
    public int AvailableBeds { get; set; }
}

public sealed class AustriaEInvoiceSettings
{
    public bool Enabled { get; set; }
    /// <summary>Austrian VAT ID (UID-Nummer, e.g. ATU12345678).</summary>
    public string? UidNumber { get; set; }
    /// <summary>Format profile: "ebinterface-6.1" or "peppol-en16931" (reuses EN 16931 CII).</summary>
    public string? Profile { get; set; } = "ebinterface-6.1";
    /// <summary>Federal B2G order reference (Auftragsreferenz for e-rechnung.gv.at).</summary>
    public string? DefaultOrderReference { get; set; }
    /// <summary>Seller IBAN for payment details.</summary>
    public string? SellerIban { get; set; }
}

public sealed class AustriaRksvSettings
{
    public bool Enabled { get; set; }
    /// <summary>Pluggable RKSV Signaturerstellungseinheit provider id. Defaults to "simulator-dry-run".</summary>
    public string? SignatureProvider { get; set; } = "simulator-dry-run";
    /// <summary>Austrian Steuernummer or UID-Nummer for FinanzOnline registration.</summary>
    public string? TaxNumber { get; set; }
    /// <summary>Unique Cash Register ID (Kassenidentifikationsnummer, Kassen-ID).</summary>
    public string? CashRegisterId { get; set; }
    /// <summary>Signature certificate serial number (Zertifikatsseriennummer).</summary>
    public string? CertificateSerialNumber { get; set; }
    /// <summary>AES-256 key identifier for Umsatzzaehler encryption (dry-run simulator uses deterministic test key).</summary>
    public string? AesKeyId { get; set; }
}

public sealed class AustriaOrtstaxeSettings
{
    public bool Enabled { get; set; }
    /// <summary>Runtime rate table key in AT.json: "vienna", "tyrol-innsbruck", "salzburg", or "custom".</summary>
    public string? MunicipalityProfile { get; set; } = "vienna";
    /// <summary>Municipality / Bundesland display name.</summary>
    public string? MunicipalityName { get; set; }
    /// <summary>Municipal tax account number (Abgabenkonto / Buchungsnummer).</summary>
    public string? TaxAccountNumber { get; set; }
}

public static partial class AustriaComplianceRegistration
{
    public const string CountryCode = "AT";
    public const string PackId = "compliance-at";
    public const string AssemblyFileName = "HotelDruid.Compliance.Austria.dll";
    public const string FactoryTypeName = "HotelDruid.Compliance.Austria.AustriaCompliancePackFactory";

    public const string GaesteverzeichnisObligationId = "gaesteverzeichnis-at";
    public const string BeherbergungsstatistikObligationId = "beherbergungsstatistik-at";
    public const string EInvoiceObligationId = "einvoice-at";
    public const string RksvObligationId = "rksv-at";
    public const string OrtstaxeObligationId = "ortstaxe-at";

    public static bool IsPackEnabled(SystemConfiguration? config)
        => config is not null
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase)
           && config.Compliance?.Austria?.Enabled == true;

    public static string? ValidateSettings(string? countryCode, AustriaComplianceSettings? settings)
    {
        if (settings is null || !settings.Enabled)
            return null;
        if (!string.Equals(countryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase))
            return "Austria compliance pack requires SystemConfiguration.CountryCode to be 'AT'.";
        if (settings.Gaesteverzeichnis?.Enabled == true)
        {
            var err = ValidateGaesteverzeichnis(settings.Gaesteverzeichnis);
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
        if (settings.Rksv?.Enabled == true)
        {
            var err = ValidateRksv(settings.Rksv);
            if (err is not null) return err;
        }
        if (settings.Ortstaxe?.Enabled == true)
        {
            var err = ValidateOrtstaxe(settings.Ortstaxe);
            if (err is not null) return err;
        }
        return null;
    }

    public static string? ValidateGaesteverzeichnis(AustriaGaesteverzeichnisSettings? s)
    {
        if (s is null || !s.Enabled) return "Austrian Gästeverzeichnis obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.MunicipalityCode) || !FiveDigitRegex().IsMatch(s.MunicipalityCode.Trim()))
            return "Gästeverzeichnis requires a 5-digit Austrian MunicipalityCode (Gemeindekennzahl, e.g. 90001).";
        if (string.IsNullOrWhiteSpace(s.AccommodationName))
            return "Gästeverzeichnis requires AccommodationName.";
        return null;
    }

    public static string? ValidateBeherbergungsstatistik(AustriaBeherbergungsstatistikSettings? s)
    {
        if (s is null || !s.Enabled) return "Statistik Austria Beherbergungsstatistik obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.MunicipalityCode) || !FiveDigitRegex().IsMatch(s.MunicipalityCode.Trim()))
            return "Beherbergungsstatistik requires a 5-digit MunicipalityCode (Gemeindekennzahl).";
        if (string.IsNullOrWhiteSpace(s.EstablishmentCode))
            return "Beherbergungsstatistik requires EstablishmentCode (Betriebsnummer).";
        if (s.AvailableRooms <= 0 || s.AvailableBeds <= 0)
            return "Beherbergungsstatistik requires AvailableRooms and AvailableBeds greater than 0.";
        return null;
    }

    public static string? ValidateEInvoice(AustriaEInvoiceSettings? s)
    {
        if (s is null || !s.Enabled) return "Austrian e-invoicing obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.UidNumber) || !AustrianUidRegex().IsMatch(s.UidNumber.Trim()))
            return "Austrian e-invoicing requires a valid UidNumber (ATU followed by 8 digits, e.g. ATU12345678).";
        var profile = (s.Profile ?? "ebinterface-6.1").Trim().ToLowerInvariant();
        if (profile is not ("ebinterface-6.1" or "peppol-en16931"))
            return "Austrian e-invoicing Profile must be 'ebinterface-6.1' or 'peppol-en16931'.";
        return null;
    }

    public static string? ValidateRksv(AustriaRksvSettings? s)
    {
        if (s is null || !s.Enabled) return "Austrian RKSV (Registrierkassenpflicht) obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.TaxNumber))
            return "RKSV requires TaxNumber (Steuernummer or UID-Nummer) for FinanzOnline registration.";
        if (string.IsNullOrWhiteSpace(s.CashRegisterId))
            return "RKSV requires CashRegisterId (Kassenidentifikationsnummer).";
        if (string.IsNullOrWhiteSpace(s.CertificateSerialNumber))
            return "RKSV requires CertificateSerialNumber (Signaturzertifikat-Seriennummer).";
        return null;
    }

    public static string? ValidateOrtstaxe(AustriaOrtstaxeSettings? s)
    {
        if (s is null || !s.Enabled) return "Austrian Ortstaxe obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.MunicipalityProfile))
            return "Ortstaxe requires MunicipalityProfile (e.g. 'vienna', 'tyrol-innsbruck', 'salzburg').";
        if (string.IsNullOrWhiteSpace(s.MunicipalityName))
            return "Ortstaxe requires MunicipalityName.";
        return null;
    }

    [GeneratedRegex(@"^\d{5}$")]
    private static partial Regex FiveDigitRegex();

    [GeneratedRegex(@"^ATU\d{8}$", RegexOptions.IgnoreCase)]
    private static partial Regex AustrianUidRegex();
}
