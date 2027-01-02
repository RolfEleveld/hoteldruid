using System.Text.RegularExpressions;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

public sealed class SpainComplianceSettingsDto
{
    public bool Enabled { get; set; }
    public SpainHospedajesSettingsDto? Hospedajes { get; set; }
    public SpainIneEohSettingsDto? IneEoh { get; set; }
    public SpainVeriFactuSettingsDto? VeriFactu { get; set; }
    public SpainTicketBaiSettingsDto? TicketBai { get; set; }
    public SpainTouristTaxSettingsDto? TouristTax { get; set; }
}

public sealed class SpainTicketBaiSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Basque foral province: "araba", "bizkaia" (BATUZ), or "gipuzkoa".</summary>
    public string? Province { get; set; } = "bizkaia";
    /// <summary>Spanish issuer NIF/CIF (e.g. B48123456).</summary>
    public string? IssuerNif { get; set; }
    /// <summary>Legal name of the invoice issuer (ApellidosNombreRazonSocial).</summary>
    public string? IssuerName { get; set; }
    /// <summary>Registered TicketBAI software license code (LicenciaTBAI) assigned by the foral Hacienda.</summary>
    public string? LicenseTbai { get; set; }
    /// <summary>NIF of the software developer entity (EntidadDesarrolladora).</summary>
    public string? DeveloperNif { get; set; }
    /// <summary>Registered software name.</summary>
    public string? SoftwareName { get; set; } = "HotelDruid";
    /// <summary>Registered software version.</summary>
    public string? SoftwareVersion { get; set; } = "1.0";
    /// <summary>Pluggable XAdES-EPES signer provider id. Defaults to "simulator-dry-run".</summary>
    public string? SignerProvider { get; set; } = "simulator-dry-run";
    /// <summary>For Bizkaia only: include BATUZ LROE (Libro Registro de Operaciones Económicas) summary metadata.</summary>
    public bool BatuzLroeEnabled { get; set; } = true;
    /// <summary>Path to PKCS#12 (.pfx/.p12) X.509 signing certificate for SignerProvider = "x509-xades-epes".</summary>
    public string? CertificatePath { get; set; }
    /// <summary>Optional password for CertificatePath (prefer CertificatePasswordEnvVar in production).</summary>
    public string? CertificatePassword { get; set; }
    /// <summary>Optional environment variable name holding the PKCS#12 certificate password.</summary>
    public string? CertificatePasswordEnvVar { get; set; }
    /// <summary>Optional SHA-256 base64 override for the provincial TicketBAI signature policy document hash.</summary>
    public string? PolicyHashOverride { get; set; }
}

public sealed class SpainHospedajesSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Pluggable police channel: "ses-hospedajes" (national default), "mossos" (Catalonia), or "ertzaintza" (Basque Country).</summary>
    public string? Channel { get; set; } = "ses-hospedajes";
    /// <summary>Landlord / company code (codigoArrendador for SES.HOSPEDAJES).</summary>
    public string? LandlordCode { get; set; }
    /// <summary>Establishment code assigned by MIR (SES.HOSPEDAJES), Mossos d'Esquadra, or Ertzaintza.</summary>
    public string? EstablishmentCode { get; set; }
    /// <summary>Default communication type for SES.HOSPEDAJES: "PV" (Parte de Viajeros, check-in) or "RH" (Reserva de Hospedaje).</summary>
    public string? CommunicationType { get; set; } = "PV";
}

public sealed class SpainIneEohSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>INE establishment order number (Nº de Orden on IRIA).</summary>
    public string? EstablishmentOrderNumber { get; set; }
    /// <summary>Mandatory informant email required by INE IRIA XML upload.</summary>
    public string? InformantEmail { get; set; }
    /// <summary>Hotel category (e.g. "1*", "2*", "3*", "4*", "5*", "5*GL", "Hostal").</summary>
    public string? Category { get; set; } = "3*";
    /// <summary>2-digit INE province code (e.g. "08" Barcelona, "28" Madrid, "07" Illes Balears).</summary>
    public string? ProvinceCode { get; set; }
    /// <summary>Total offered rooms.</summary>
    public int? TotalRooms { get; set; }
    /// <summary>Total offered bed-places (plazas).</summary>
    public int? TotalBeds { get; set; }
}

public sealed class SpainVeriFactuSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Spanish issuer NIF/CIF (e.g. B12345678).</summary>
    public string? IssuerNif { get; set; }
    /// <summary>Legal name of the invoice issuer (NombreRazon).</summary>
    public string? IssuerName { get; set; }
    /// <summary>Mode: "verifactu" (default, immediate AEAT remittance) or "no-verifactu" (local chained archive).</summary>
    public string? Mode { get; set; } = "verifactu";
    /// <summary>2-char software system identifier (IdSistemaInformatico).</summary>
    public string? SystemId { get; set; } = "HD";
    /// <summary>Software version declared in SistemaInformatico.</summary>
    public string? SystemVersion { get; set; } = "1.0";
    /// <summary>Optional initial previous hash (Huella) when continuing an existing chain.</summary>
    public string? InitialPreviousHash { get; set; }
}

public sealed class SpainTouristTaxSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Regional profile: "catalonia-ieet", "balearic-its", or "custom".</summary>
    public string? RegionProfile { get; set; } = "catalonia-ieet";
    /// <summary>Tourism registry number (e.g. Catalonia RTC number required on Modelo 950).</summary>
    public string? TourismRegistryNumber { get; set; }
    /// <summary>Taxpayer NIF/CIF.</summary>
    public string? TaxId { get; set; }
    /// <summary>Municipality name (e.g. Barcelona, Palma).</summary>
    public string? MunicipalityName { get; set; }
    /// <summary>Reporting period: "semiannual" (Catalonia IEET Modelo 950), "quarterly", or "annual" (Balearic ITS).</summary>
    public string? ReportingPeriod { get; set; } = "semiannual";
    /// <summary>Base regional rate per taxable person-night in EUR.</summary>
    public decimal? RatePerNight { get; set; }
    /// <summary>Optional municipal surcharge per taxable person-night in EUR (e.g. Barcelona surcharge).</summary>
    public decimal? MunicipalSurchargePerNight { get; set; }
    /// <summary>Optional max taxable nights per stay (7 for Catalonia IEET; null/0 for uncapped).</summary>
    public int? MaxTaxableNightsPerStay { get; set; } = 7;
}

public static partial class SpainComplianceRegistration
{
    public const string CountryCode = "ES";
    public const string PackId = "compliance-es";
    public const string HospedajesObligationId = "hospedajes-es";
    public const string IneEohObligationId = "ine-eoh";
    public const string VeriFactuObligationId = "verifactu-es";
    public const string TicketBaiObligationId = "ticketbai-es";
    public const string TouristTaxObligationId = "tourist-tax-es";

    public static bool IsPackEnabled(SystemConfiguration? config)
        => config is not null
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase)
           && config.Compliance?.Spain?.Enabled == true;

    public static string? ValidateSettings(string? countryCode, SpainComplianceSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return null;

        if (!string.Equals(countryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase))
            return "Spain compliance pack requires SystemConfiguration.CountryCode to be 'ES'.";

        if (settings.Hospedajes?.Enabled == true)
        {
            var err = ValidateHospedajes(settings.Hospedajes);
            if (err is not null) return err;
        }
        if (settings.IneEoh?.Enabled == true)
        {
            var err = ValidateIneEoh(settings.IneEoh);
            if (err is not null) return err;
        }
        if (settings.VeriFactu?.Enabled == true && settings.TicketBai?.Enabled == true)
            return "VeriFactu (national AEAT) and TicketBAI (Basque Country: Araba/Bizkaia/Gipuzkoa) are mutually exclusive alternatives; enable only the regime that applies to the hotel's province.";
        if (settings.VeriFactu?.Enabled == true)
        {
            var err = ValidateVeriFactu(settings.VeriFactu);
            if (err is not null) return err;
        }
        if (settings.TicketBai?.Enabled == true)
        {
            var err = ValidateTicketBai(settings.TicketBai);
            if (err is not null) return err;
        }
        if (settings.TouristTax?.Enabled == true)
        {
            var err = ValidateTouristTax(settings.TouristTax);
            if (err is not null) return err;
        }
        return null;
    }

    public static string? ValidateHospedajes(SpainHospedajesSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "Guest & contract registration obligation is disabled.";
        var ch = (settings.Channel ?? "ses-hospedajes").Trim().ToLowerInvariant();
        if (ch is not ("ses-hospedajes" or "mossos" or "ertzaintza"))
            return "Hospedajes channel must be 'ses-hospedajes', 'mossos', or 'ertzaintza'.";
        if (string.IsNullOrWhiteSpace(settings.EstablishmentCode))
            return "Hospedajes requires EstablishmentCode (codigoEstablecimiento).";
        if (ch == "ses-hospedajes" && string.IsNullOrWhiteSpace(settings.LandlordCode))
            return "SES.HOSPEDAJES requires LandlordCode (codigoArrendador).";
        var comm = (settings.CommunicationType ?? "PV").Trim().ToUpperInvariant();
        if (comm is not ("PV" or "RH"))
            return "SES.HOSPEDAJES CommunicationType must be 'PV' (Parte de Viajeros) or 'RH' (Reserva de Hospedaje).";
        return null;
    }

    public static string? ValidateIneEoh(SpainIneEohSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "INE Encuesta de Ocupación Hotelera obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.EstablishmentOrderNumber))
            return "INE EOH requires EstablishmentOrderNumber (Nº de Orden).";
        if (string.IsNullOrWhiteSpace(settings.InformantEmail) || !settings.InformantEmail.Contains('@'))
            return "INE EOH requires a valid InformantEmail (mandatory on IRIA XML upload).";
        if (string.IsNullOrWhiteSpace(settings.ProvinceCode) || !TwoDigitRegex().IsMatch(settings.ProvinceCode.Trim()))
            return "INE EOH requires a 2-digit INE ProvinceCode (e.g. '08', '28', '07').";
        return null;
    }

    public static string? ValidateVeriFactu(SpainVeriFactuSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "VeriFactu obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.IssuerNif) || !SpanishNifRegex().IsMatch(settings.IssuerNif.Trim().ToUpperInvariant()))
            return "VeriFactu requires a valid 9-character Spanish IssuerNif (NIF/CIF, e.g. B12345678).";
        if (string.IsNullOrWhiteSpace(settings.IssuerName))
            return "VeriFactu requires IssuerName (NombreRazon).";
        var mode = (settings.Mode ?? "verifactu").Trim().ToLowerInvariant();
        if (mode is not ("verifactu" or "no-verifactu"))
            return "VeriFactu Mode must be 'verifactu' or 'no-verifactu'.";
        return null;
    }

    public static string? ValidateTicketBai(SpainTicketBaiSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "TicketBAI obligation is disabled.";
        var province = (settings.Province ?? "").Trim().ToLowerInvariant();
        if (province is not ("araba" or "bizkaia" or "gipuzkoa"))
            return "TicketBAI Province must be 'araba', 'bizkaia', or 'gipuzkoa'.";
        if (string.IsNullOrWhiteSpace(settings.IssuerNif) || !SpanishNifRegex().IsMatch(settings.IssuerNif.Trim().ToUpperInvariant()))
            return "TicketBAI requires a valid 9-character Spanish IssuerNif (NIF/CIF, e.g. B48123456).";
        if (string.IsNullOrWhiteSpace(settings.IssuerName))
            return "TicketBAI requires IssuerName (ApellidosNombreRazonSocial).";
        if (string.IsNullOrWhiteSpace(settings.LicenseTbai))
            return "TicketBAI requires LicenseTbai (LicenciaTBAI registered with the foral Hacienda).";
        if (string.IsNullOrWhiteSpace(settings.DeveloperNif) || !SpanishNifRegex().IsMatch(settings.DeveloperNif.Trim().ToUpperInvariant()))
            return "TicketBAI requires a valid 9-character DeveloperNif (EntidadDesarrolladora).";
        return null;
    }

    public static string? ValidateTouristTax(SpainTouristTaxSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "Regional tourist tax obligation is disabled.";
        var profile = (settings.RegionProfile ?? "catalonia-ieet").Trim().ToLowerInvariant();
        if (profile is not ("catalonia-ieet" or "balearic-its" or "custom"))
            return "TouristTax RegionProfile must be 'catalonia-ieet', 'balearic-its', or 'custom'.";
        if (string.IsNullOrWhiteSpace(settings.MunicipalityName))
            return "TouristTax requires MunicipalityName.";
        if (profile == "catalonia-ieet" && string.IsNullOrWhiteSpace(settings.TourismRegistryNumber))
            return "Catalonia IEET (Modelo 950) requires TourismRegistryNumber (RTC).";
        var period = (settings.ReportingPeriod ?? "semiannual").Trim().ToLowerInvariant();
        if (period is not ("semiannual" or "quarterly" or "annual" or "monthly"))
            return "TouristTax ReportingPeriod must be 'semiannual', 'quarterly', 'annual', or 'monthly'.";
        return null;
    }

    [GeneratedRegex(@"^\d{2}$")]
    private static partial Regex TwoDigitRegex();

    [GeneratedRegex(@"^[A-Z0-9][0-9]{7}[A-Z0-9]$")]
    private static partial Regex SpanishNifRegex();
}
