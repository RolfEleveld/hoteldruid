using System.Text.RegularExpressions;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

public sealed class UkComplianceSettings
{
    public bool Enabled { get; set; }
    public UkHotelRecords1972Settings? HotelRecords1972 { get; set; }
    public UkMtdVatSettings? MtdVat { get; set; }
    public UkVisitorLevySettings? VisitorLevy { get; set; }
    public UkOccupancySurveySettings? OccupancySurvey { get; set; }
}

public sealed class UkHotelRecords1972Settings
{
    public bool Enabled { get; set; }
    /// <summary>Name of the hotel / premises under the Immigration (Hotel Records) Order 1972 (SI 1972/1689).</summary>
    public string? PremisesName { get; set; }
    /// <summary>Optional premises address / postcode.</summary>
    public string? PremisesAddress { get; set; }
}

public sealed class UkMtdVatSettings
{
    public bool Enabled { get; set; }
    /// <summary>9-digit UK VAT Registration Number (VRN, e.g. GB123456789 or 123456789).</summary>
    public string? VatRegistrationNumber { get; set; }
    /// <summary>Pluggable HMRC MTD VAT submission provider id. Defaults to "simulator-dry-run".</summary>
    public string? SubmissionProvider { get; set; } = "simulator-dry-run";
    /// <summary>Reporting cadence: "quarterly" (default) or "monthly".</summary>
    public string? ReportingPeriod { get; set; } = "quarterly";
}

public sealed class UkVisitorLevySettings
{
    public bool Enabled { get; set; }
    /// <summary>Runtime rate table key in GB.json: "edinburgh-visitor-levy", "wales-visitor-levy", or "custom".</summary>
    public string? LocalAuthorityProfile { get; set; } = "edinburgh-visitor-levy";
    /// <summary>Local authority / council name (e.g. City of Edinburgh Council).</summary>
    public string? LocalAuthorityName { get; set; }
    /// <summary>Optional accommodation registration number (e.g. Welsh statutory register / Scottish council ID).</summary>
    public string? RegistrationNumber { get; set; }
}

public sealed class UkOccupancySurveySettings
{
    public bool Enabled { get; set; }
    /// <summary>Optional VisitEngland / VisitScotland / Visit Wales / ONS establishment reference (survey is voluntary unless ONS statutory notice applies).</summary>
    public string? EstablishmentReference { get; set; }
    public int AvailableRooms { get; set; }
    public int AvailableBeds { get; set; }
}

public static partial class UkComplianceRegistration
{
    public const string CountryCode = "GB";
    public const string PackId = "compliance-gb";
    public const string AssemblyFileName = "HotelDruid.Compliance.UnitedKingdom.dll";
    public const string FactoryTypeName = "HotelDruid.Compliance.UnitedKingdom.UkCompliancePackFactory";

    public const string HotelRecordsObligationId = "hotel-records-1972-gb";
    public const string MtdVatObligationId = "mtd-vat-gb";
    public const string VisitorLevyObligationId = "visitor-levy-gb";
    public const string OccupancySurveyObligationId = "occupancy-survey-gb";

    public static bool IsPackEnabled(SystemConfiguration? config)
        => config is not null
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase)
           && config.Compliance?.UnitedKingdom?.Enabled == true;

    public static string? ValidateSettings(string? countryCode, UkComplianceSettings? settings)
    {
        if (settings is null || !settings.Enabled) return null;
        if (!string.Equals(countryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase))
            return "United Kingdom compliance pack requires SystemConfiguration.CountryCode to be 'GB'.";
        if (settings.HotelRecords1972?.Enabled == true)
        {
            var err = ValidateHotelRecords(settings.HotelRecords1972);
            if (err is not null) return err;
        }
        if (settings.MtdVat?.Enabled == true)
        {
            var err = ValidateMtdVat(settings.MtdVat);
            if (err is not null) return err;
        }
        if (settings.VisitorLevy?.Enabled == true)
        {
            var err = ValidateVisitorLevy(settings.VisitorLevy);
            if (err is not null) return err;
        }
        if (settings.OccupancySurvey?.Enabled == true)
        {
            var err = ValidateOccupancySurvey(settings.OccupancySurvey);
            if (err is not null) return err;
        }
        return null;
    }

    public static string? ValidateHotelRecords(UkHotelRecords1972Settings? s)
    {
        if (s is null || !s.Enabled) return "UK Immigration (Hotel Records) Order 1972 obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.PremisesName))
            return "Hotel Records Order 1972 requires PremisesName.";
        return null;
    }

    public static string? ValidateMtdVat(UkMtdVatSettings? s)
    {
        if (s is null || !s.Enabled) return "UK Making Tax Digital for VAT obligation is disabled.";
        var vrn = (s.VatRegistrationNumber ?? "").Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (vrn.StartsWith("GB", StringComparison.Ordinal)) vrn = vrn[2..];
        if (!NineDigitVrnRegex().IsMatch(vrn))
            return "MTD for VAT requires a 9-digit UK VatRegistrationNumber (e.g. GB123456789 or 123456789).";
        var period = (s.ReportingPeriod ?? "quarterly").Trim().ToLowerInvariant();
        if (period is not ("quarterly" or "monthly"))
            return "MTD for VAT ReportingPeriod must be 'quarterly' or 'monthly'.";
        return null;
    }

    public static string? ValidateVisitorLevy(UkVisitorLevySettings? s)
    {
        if (s is null || !s.Enabled) return "UK local visitor levy obligation is disabled.";
        if (string.IsNullOrWhiteSpace(s.LocalAuthorityProfile))
            return "Visitor levy requires LocalAuthorityProfile (e.g. 'edinburgh-visitor-levy', 'wales-visitor-levy').";
        if (string.IsNullOrWhiteSpace(s.LocalAuthorityName))
            return "Visitor levy requires LocalAuthorityName.";
        return null;
    }

    public static string? ValidateOccupancySurvey(UkOccupancySurveySettings? s)
    {
        if (s is null || !s.Enabled) return "UK occupancy survey export is disabled.";
        if (s.AvailableRooms <= 0 || s.AvailableBeds <= 0)
            return "UK occupancy survey requires AvailableRooms and AvailableBeds greater than 0.";
        return null;
    }

    [GeneratedRegex(@"^\d{9}$")]
    private static partial Regex NineDigitVrnRegex();
}
