using System.Text.RegularExpressions;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

/// <summary>
/// Describes one data field that a hotel must collect from a guest, stay, hotel profile, or invoice
/// to satisfy a national compliance obligation. Missing required fields must always be reported as
/// missing ("empty is empty"; no placeholder values).
/// </summary>
public sealed record ComplianceFieldRequirement(
    string FieldKey,
    string Scope,
    string Label,
    string Description,
    bool Required,
    string? FormatHint = null,
    bool StoredInComplianceBag = false);

/// <summary>
/// Describes what a hotel must deliver to satisfy a national compliance obligation:
/// format, file extension, MIME type, legal deadline, frequency, and official spec citation.
/// </summary>
public sealed record ComplianceDeliverySpec(
    string Format,
    string FileExtension,
    string ContentType,
    string DeadlineRule,
    string Frequency,
    bool TransmissionDryRunOnly,
    string? OfficialSpecName = null,
    string? OfficialSpecUrl = null);

/// <summary>
/// Static descriptor of one compliance obligation inside a country pack, modelling both
/// what must be COLLECTED and what must be DELIVERED.
/// </summary>
public sealed record ComplianceObligationDescriptor(
    string ObligationId,
    string CountryCode,
    string Name,
    string Category,
    string Description,
    IReadOnlyList<ComplianceFieldRequirement> RequiredToCollect,
    ComplianceDeliverySpec Delivery,
    IReadOnlyList<string> RequiredSettingsKeys,
    bool LinkedExistingAddOn = false);

/// <summary>
/// Static descriptor of a country compliance pack (e.g. Italy).
/// </summary>
public sealed record CompliancePackDescriptor(
    string CountryCode,
    string CountryName,
    string PackId,
    string DisplayName,
    string Description,
    IReadOnlyList<ComplianceObligationDescriptor> Obligations);

/// <summary>
/// One missing or invalid required field discovered during compliance validation.
/// </summary>
public sealed record ComplianceMissingItem(
    string ObligationId,
    string Scope,
    string EntityId,
    string EntityLabel,
    string FieldKey,
    string Message);

public sealed record ComplianceValidationResult(
    bool IsValid,
    IReadOnlyList<ComplianceMissingItem> MissingItems)
{
    public static ComplianceValidationResult Valid() => new(true, Array.Empty<ComplianceMissingItem>());
}

public sealed record ComplianceGeneratedDocument(
    string DocumentId,
    string CountryCode,
    string ObligationId,
    string Format,
    string FileName,
    string ContentType,
    string Content,
    DateTime GeneratedAtUtc,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    int RecordCount,
    bool DryRun,
    string Status,
    Dictionary<string, object?> Summary,
    byte[]? BinaryContent = null);

public sealed record ComplianceDocumentRecord(
    string DocumentId,
    string CountryCode,
    string ObligationId,
    string Format,
    string FileName,
    string ContentType,
    DateTime GeneratedAtUtc,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    int RecordCount,
    bool DryRun,
    string Status,
    Dictionary<string, object?> Summary);

public sealed record ComplianceObligationStatusDto(
    string ObligationId,
    string Name,
    string Category,
    string Description,
    bool Enabled,
    bool Configured,
    string? ConfigurationError,
    IReadOnlyList<ComplianceFieldRequirement> RequiredToCollect,
    ComplianceDeliverySpec Delivery,
    bool LinkedExistingAddOn,
    int MissingItemCount,
    DateTime? LastGeneratedAtUtc,
    string? LastDocumentId);

public sealed record CompliancePackStatusDto(
    string CountryCode,
    string CountryName,
    string PackId,
    string DisplayName,
    bool PackEnabled,
    bool AssemblyLoaded,
    string? ConfigurationError,
    IReadOnlyList<ComplianceObligationStatusDto> Obligations,
    ComplianceValidationResult Readiness);

public sealed record CompliancePackSummaryDto(
    string CountryCode,
    string CountryName,
    string PackId,
    string DisplayName,
    bool PackEnabled,
    bool AssemblyLoaded,
    int EnabledObligationCount,
    int TotalObligationCount);

public sealed record CompliancePeriodRequest(
    DateOnly? PeriodFrom = null,
    DateOnly? PeriodTo = null,
    string? RegionalChannel = null);

public sealed record ComplianceRunDueRequest(
    DateOnly? AsOfDate = null);

public sealed record ComplianceRunDueItemResult(
    string ObligationId,
    string Status,
    string? DocumentId,
    string? FileName,
    int RecordCount,
    int MissingCount,
    string? Message);

public sealed record ComplianceRunDueResult(
    string CountryCode,
    DateOnly AsOfDate,
    DateTime ExecutedAtUtc,
    IReadOnlyList<ComplianceRunDueItemResult> Results);

/// <summary>
/// Country-agnostic snapshot passed from HotelDruid.Api into an enabled country compliance pack
/// so the pack assembly never needs a reference to HotelDruid.Api or its storage layer.
/// </summary>
public sealed record ComplianceGuestSnapshot(
    string ClientId,
    string? LastName,
    string? FirstName,
    string? Gender,
    DateTime? DateOfBirth,
    string? BirthCity,
    string? BirthRegion,
    string? BirthNation,
    string? Nationality,
    string? Nation,
    string? Region,
    string? City,
    string? DocumentType,
    string? DocumentNumber,
    DateTime? DocumentExpiry,
    string? DocumentCity,
    string? DocumentRegion,
    string? DocumentNation,
    string? TaxCode,
    string? VatNumber,
    IReadOnlyDictionary<string, string> ComplianceFields);

public sealed record ComplianceStaySnapshot(
    string BookingId,
    int Year,
    string? RoomId,
    DateOnly ArrivalDate,
    DateOnly DepartureDate,
    string Status,
    int GuestCount,
    decimal CityTaxTotal,
    string? LeadClientId,
    IReadOnlyList<ComplianceGuestSnapshot> Guests);

public sealed record ComplianceInvoiceCityTaxSnapshot(
    string DocumentId,
    string DocumentNumber,
    DateOnly IssueDate,
    string? BookingId,
    decimal CityTaxTotal,
    string Currency,
    decimal NetTotal = 0m,
    decimal TaxTotal = 0m,
    decimal GrossTotal = 0m);

public sealed record ComplianceGenerationContext(
    SystemConfiguration Configuration,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    DateTime UtcNow,
    string? HotelName,
    int TotalRooms,
    int TotalBeds,
    IReadOnlyList<ComplianceStaySnapshot> Stays,
    IReadOnlyList<ComplianceInvoiceCityTaxSnapshot> Invoices,
    string? RegionalChannelOverride = null,
    ComplianceTaxRateTable? TaxRateTable = null,
    ComplianceTaxRateTable? VatRateTable = null,
    string? StateRoot = null);

/// <summary>
/// Implemented by every optional country compliance pack assembly (e.g. HotelDruid.Compliance.Italy).
/// Core discovers packs lazily through reflection only when the hotel enables that country pack.
/// </summary>
public interface ICountryCompliancePack
{
    string CountryCode { get; }
    string CountryName { get; }
    string PackId { get; }
    string DisplayName { get; }

    CompliancePackDescriptor Describe();
    bool IsPackEnabled(SystemConfiguration? config);
    bool IsObligationEnabled(SystemConfiguration? config, string obligationId);
    string? ValidatePackConfiguration(SystemConfiguration? config);
    string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId);
    IReadOnlyList<ComplianceFieldRequirement> GetActiveGuestFields(SystemConfiguration? config);
    ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context);
    ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context);
    IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config);
    IReadOnlyList<EventTypeDescriptor> GetEventTypes(SystemConfiguration? config);
    IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate);

    /// <summary>Describes which parts of a generated document belong to which guests, and how long to retain it.</summary>
    ComplianceDocumentPrivacy? GetDocumentPrivacy(string obligationId, ComplianceGeneratedDocument document, ComplianceGenerationContext context) => null;
}

/// <summary>
/// Pluggable regional statistics channel contract (used by Italy ISTAT with Ross1000 as first channel).
/// </summary>
public interface IRegionalStatisticsChannel
{
    string ChannelId { get; }
    string DisplayName { get; }
    string Format { get; }
    string FileExtension { get; }
    string ContentType { get; }
    string? OfficialSpecUrl { get; }
    ComplianceValidationResult Validate(ComplianceGenerationContext context);
    ComplianceGeneratedDocument Generate(ComplianceGenerationContext context);
}

/// <summary>
/// Container in SystemConfiguration for all optional country compliance packs.
/// Every pack is null / disabled by default.
/// </summary>
public sealed class CountryComplianceSettingsDto
{
    public ItalyComplianceSettingsDto? Italy { get; set; }
    public GermanyComplianceSettingsDto? Germany { get; set; }
    public SpainComplianceSettingsDto? Spain { get; set; }
    public SwitzerlandComplianceSettings? Switzerland { get; set; }
    public AustriaComplianceSettings? Austria { get; set; }
    public UkComplianceSettings? UnitedKingdom { get; set; }

    public string? Validate(string? countryCode)
    {
        if (Italy is not null)
        {
            var err = ItalyComplianceRegistration.ValidateSettings(countryCode, Italy);
            if (err is not null)
                return err;
        }
        if (Germany is not null)
        {
            var err = GermanyComplianceRegistration.ValidateSettings(countryCode, Germany);
            if (err is not null)
                return err;
        }
        if (Spain is not null)
        {
            var err = SpainComplianceRegistration.ValidateSettings(countryCode, Spain);
            if (err is not null)
                return err;
        }
        if (Switzerland is not null)
        {
            var err = SwitzerlandComplianceRegistration.ValidateSettings(countryCode, Switzerland);
            if (err is not null)
                return err;
        }
        if (Austria is not null)
        {
            var err = AustriaComplianceRegistration.ValidateSettings(countryCode, Austria);
            if (err is not null)
                return err;
        }
        if (UnitedKingdom is not null)
        {
            var err = UkComplianceRegistration.ValidateSettings(countryCode, UnitedKingdom);
            if (err is not null)
                return err;
        }
        return null;
    }
}

public sealed class ItalyComplianceSettingsDto
{
    /// <summary>Master switch for the Italy compliance pack. Requires SystemConfiguration.CountryCode == "IT".</summary>
    public bool Enabled { get; set; }

    public AlloggiatiWebSettingsDto? AlloggiatiWeb { get; set; }
    public IstatStatisticsSettingsDto? Istat { get; set; }
    public ItalyCityTaxSettingsDto? CityTax { get; set; }
    public ItalyCorrispettiviSettingsDto? Corrispettivi { get; set; }
    public ItalyRtSettingsDto? Rt { get; set; }
}

public sealed class ItalyCorrispettiviSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Pluggable RT / fiscal receipt provider id. Defaults to "simulator-dry-run".</summary>
    public string? Provider { get; set; } = "simulator-dry-run";
    /// <summary>Procedure mode: "rt" (Registratore Telematico) or "documento-commerciale-online" (Agenzia Entrate web procedure).</summary>
    public string? ProcedureMode { get; set; } = "rt";
    /// <summary>11-digit Italian Partita IVA of the accommodation operator.</summary>
    public string? VatNumber { get; set; }
    /// <summary>Certified Registratore Telematico device serial / matricola (required when ProcedureMode is "rt").</summary>
    public string? DeviceId { get; set; }
    /// <summary>VAT rate category key resolved from the dated runtime IT VAT table (default "accommodation").</summary>
    public string? VatCategoryCode { get; set; } = "accommodation";
}

public sealed class AlloggiatiWebSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Codice struttura assigned by the Questura / Alloggiati Web portal.</summary>
    public string? StructureCode { get; set; }
    /// <summary>Alloggiati Web portal username.</summary>
    public string? Username { get; set; }
    /// <summary>Two-letter Italian province code of the Questura (e.g. MI, RM, FI).</summary>
    public string? QuesturaProvince { get; set; }
    /// <summary>Live SOAP transmission stays off (dry-run only) until a live hotel onboards.</summary>
    public bool DryRunOnly { get; set; } = true;
}

public sealed class IstatStatisticsSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Pluggable regional channel id. Defaults to "ross1000".</summary>
    public string? RegionalChannel { get; set; } = "ross1000";
    /// <summary>Regional accommodation structure code (Codice Struttura / CIR / CIN).</summary>
    public string? StructureCode { get; set; }
    /// <summary>6-digit ISTAT municipality code (optional, recommended for regional exports).</summary>
    public string? MunicipalityIstatCode { get; set; }
    /// <summary>Optional override for total available rooms.</summary>
    public int? TotalRooms { get; set; }
    /// <summary>Optional override for total available beds.</summary>
    public int? TotalBeds { get; set; }
}

public sealed class ItalyCityTaxSettingsDto
{
    public bool Enabled { get; set; }
    /// <summary>Name of the Italian municipality levying imposta di soggiorno.</summary>
    public string? MunicipalityName { get; set; }
    /// <summary>2-letter Italian province code of the municipality (e.g. MI, RM; required for MEF annual declaration).</summary>
    public string? MunicipalityProvince { get; set; }
    /// <summary>4-character Belfiore cadastral code of the municipality (e.g. F205 Milano, H501 Roma).</summary>
    public string? CadastralCode { get; set; }
    /// <summary>Periodic municipal return cadence: "monthly" or "quarterly" (default).</summary>
    public string? ReportingPeriod { get; set; } = "quarterly";
    /// <summary>Accommodation manager Codice Fiscale or Partita IVA for the annual MEF declaration.</summary>
    public string? TaxPayerFiscalCode { get; set; }
    /// <summary>Legal name / Denominazione / Ragione sociale of the accommodation manager (Record B field 40; falls back to HotelName).</summary>
    public string? ManagerLegalName { get; set; }
    /// <summary>Ordinary email address (PEO) of the manager/structure (required for MEF annual declaration).</summary>
    public string? ManagerEmail { get; set; }
    /// <summary>Telephone number of the manager/structure (required for MEF annual declaration).</summary>
    public string? ManagerPhone { get; set; }
    /// <summary>Optional certified email (PEC) of the manager/structure.</summary>
    public string? ManagerPec { get; set; }
    /// <summary>Street / Piazza of the accommodation and fiscal domicile (required for MEF annual declaration).</summary>
    public string? Street { get; set; }
    /// <summary>House number (Numero civico, e.g. "10" or "SNC"; required for MEF annual declaration).</summary>
    public string? StreetNumber { get; set; }
    /// <summary>5-digit Italian postal code (C.A.P.; required for MEF annual declaration).</summary>
    public string? PostalCode { get; set; }
    /// <summary>ATECO activity code of the commercial accommodation (e.g. "551000"; required for MEF annual declaration).</summary>
    public string? AtecoCode { get; set; }
    /// <summary>MEF declaration type: "N" (Nuova, default) or "S" (Sostitutiva).</summary>
    public string? DeclarationType { get; set; } = "N";
    /// <summary>Optional fallback ordinary city-tax rate per night (EUR) for quarters with zero taxable nights.</summary>
    public decimal? StandardRatePerNight { get; set; }
    /// <summary>Optional payment references (Estremi dei versamenti, Record D field 6).</summary>
    public string? PaymentReferences { get; set; }
    /// <summary>Optional general annotations (Annotazioni generali, Record E field 6).</summary>
    public string? GeneralNotes { get; set; }
    /// <summary>Optional accommodation category label (e.g. Albergo 3 stelle).</summary>
    public string? StructureCategory { get; set; }
    /// <summary>Runtime municipality rate table key in compliance_tax_rates (e.g. "roma-capitale").</summary>
    public string? MunicipalityRateKey { get; set; }
    /// <summary>Category code in the municipality rate table (e.g. "hotel-4", "bb", "campeggio").</summary>
    public string? StructureCategoryCode { get; set; }
}

/// <summary>
/// Pure validation helpers for the Italy compliance pack settings so core can check activation
/// without loading the optional HotelDruid.Compliance.Italy assembly.
/// </summary>
public static partial class ItalyComplianceRegistration
{
    public const string CountryCode = "IT";
    public const string PackId = "compliance-it";
    public const string AlloggiatiObligationId = "alloggiati-web";
    public const string IstatObligationId = "istat-statistics";
    public const string CityTaxPeriodicObligationId = "city-tax-periodic";
    public const string CityTaxAnnualObligationId = "city-tax-annual";
    public const string FatturaPaObligationId = "fatturapa";
    public const string CorrispettiviObligationId = "corrispettivi";

    public static bool IsPackEnabled(SystemConfiguration? config)
        => config is not null
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase)
           && config.Compliance?.Italy?.Enabled == true;

    public static bool IsRtEnabled(SystemConfiguration? config)
        => IsPackEnabled(config)
           && config!.Compliance?.Italy?.Rt?.Enabled == true;

    public static string? ValidateSettings(string? countryCode, ItalyComplianceSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return null;

        if (!string.Equals(countryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase))
            return "Italy compliance pack requires SystemConfiguration.CountryCode to be 'IT'.";

        if (settings.AlloggiatiWeb?.Enabled == true)
        {
            var err = ValidateAlloggiati(settings.AlloggiatiWeb);
            if (err is not null)
                return err;
        }

        if (settings.Istat?.Enabled == true)
        {
            var err = ValidateIstat(settings.Istat);
            if (err is not null)
                return err;
        }

        if (settings.CityTax?.Enabled == true)
        {
            var err = ValidateCityTax(settings.CityTax);
            if (err is not null)
                return err;
        }

        if (settings.Corrispettivi?.Enabled == true)
        {
            var err = ValidateCorrispettivi(settings.Corrispettivi);
            if (err is not null)
                return err;
        }

        return null;
    }

    public static string? ValidateAlloggiati(AlloggiatiWebSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "Alloggiati Web obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.StructureCode))
            return "Alloggiati Web requires a StructureCode (Codice Struttura) assigned by the Questura.";
        if (string.IsNullOrWhiteSpace(settings.Username))
            return "Alloggiati Web requires a portal Username.";
        if (!string.IsNullOrWhiteSpace(settings.QuesturaProvince)
            && !TwoLetterProvinceRegex().IsMatch(settings.QuesturaProvince.Trim()))
            return "Alloggiati Web QuesturaProvince must be a 2-letter Italian province code (e.g. MI, RM).";
        return null;
    }

    public static string? ValidateIstat(IstatStatisticsSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "ISTAT tourism statistics obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.StructureCode))
            return "ISTAT tourism statistics requires a regional StructureCode (CIR/CIN/ISTAT code).";
        if (settings.TotalRooms is < 0 || settings.TotalBeds is < 0)
            return "ISTAT TotalRooms and TotalBeds cannot be negative.";
        return null;
    }

    public static string? ValidateCityTax(ItalyCityTaxSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "Imposta di soggiorno obligation is disabled.";
        if (string.IsNullOrWhiteSpace(settings.MunicipalityName))
            return "Imposta di soggiorno requires MunicipalityName.";
        var cadastral = settings.CadastralCode?.Trim();
        if (string.IsNullOrWhiteSpace(cadastral) || !CadastralCodeRegex().IsMatch(cadastral))
            return "Imposta di soggiorno requires a 4-character Belfiore CadastralCode (e.g. F205, H501).";
        var period = (settings.ReportingPeriod ?? "quarterly").Trim().ToLowerInvariant();
        if (period is not ("monthly" or "quarterly"))
            return "Imposta di soggiorno ReportingPeriod must be 'monthly' or 'quarterly'.";
        return null;
    }

    public static string? ValidateCorrispettivi(ItalyCorrispettiviSettingsDto? settings)
    {
        if (settings is null || !settings.Enabled)
            return "Italy Corrispettivi Telematici obligation is disabled.";
        var mode = (settings.ProcedureMode ?? "rt").Trim().ToLowerInvariant();
        if (mode is not ("rt" or "documento-commerciale-online"))
            return "Corrispettivi ProcedureMode must be 'rt' or 'documento-commerciale-online'.";
        var vat = settings.VatNumber?.Trim();
        if (string.IsNullOrWhiteSpace(vat) || !ElevenDigitVatRegex().IsMatch(vat))
            return "Corrispettivi requires an 11-digit Italian VatNumber (Partita IVA).";
        if (mode == "rt" && string.IsNullOrWhiteSpace(settings.DeviceId))
            return "Corrispettivi in 'rt' mode requires DeviceId (Matricola Registratore Telematico).";
        return null;
    }

    [GeneratedRegex(@"^\d{11}$")]
    private static partial Regex ElevenDigitVatRegex();

    [GeneratedRegex(@"^[A-Za-z]{2}$")]
    private static partial Regex TwoLetterProvinceRegex();

    [GeneratedRegex(@"^[A-Za-z]\d{3}$")]
    private static partial Regex CadastralCodeRegex();
}

/// <summary>
/// Thrown when a compliance export is refused due to missing or invalid required data ("empty is empty").
/// Mapped to HTTP 400 with the full structured MissingItems list by CountryComplianceEndpoints.
/// </summary>
public sealed class ComplianceValidationException(ComplianceValidationResult validation)
    : InvalidOperationException("Compliance export refused: missing or invalid required data.")
{
    public ComplianceValidationResult Validation { get; } = validation;
}
