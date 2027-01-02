using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared;

/// <summary>
/// Categories of personal data tracked by the core GDPR privacy engine and evaluated by retention rule providers.
/// </summary>
public static class PrivacyRecordCategory
{
    public const string ClientProfile = "client-profile";
    public const string Booking = "booking";
    public const string CancelledBooking = "cancelled-booking";
    public const string GuestRegistration = "guest-registration";
    public const string Folio = "folio";
    public const string Invoice = "invoice";
    public const string Payer = "payer";
    public const string Debtor = "debtor";
    public const string Payment = "payment";
    public const string Ledger = "ledger";
    public const string Dunning = "dunning";
    public const string ChannelData = "channel-data";
    public const string Message = "message";
    public const string AccessPrincipal = "access-principal";
    public const string LinkReplication = "link-replication";
    public const string IntegrationEvent = "integration-event";
}

public static class PrivacyRequestType
{
    public const string Access = "access";
    public const string Export = "export";
    public const string Rectify = "rectify";
    public const string Erase = "erase";

    public static bool IsKnown(string? value)
        => string.Equals(value, Access, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, Export, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, Rectify, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, Erase, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? value)
        => (value ?? "").Trim().ToLowerInvariant();
}

public static class PrivacyRequestStatus
{
    public const string Open = "open";
    public const string Completed = "completed";
    public const string Rejected = "rejected";

    public static bool IsKnown(string? value)
        => string.Equals(value, Open, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, Completed, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, Rejected, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? value)
        => (value ?? "").Trim().ToLowerInvariant();
}

public static class PrivacyEraseAction
{
    public const string Delete = "delete";
    public const string Anonymize = "anonymize";
    public const string Retain = "retain";
    public const string AlreadyErased = "already-erased";
    public const string Informational = "informational";
}

/// <summary>
/// Configurable core retention defaults. Country compliance add-ons can contribute additional
/// <see cref="IRetentionRuleProvider"/> rules alongside these defaults.
/// </summary>
public sealed class PrivacySettingsDto
{
    /// <summary>Years to retain issued invoices and credit notes from issue date. Null uses conservative default (10).</summary>
    public int? InvoiceRetentionYears { get; set; }

    /// <summary>Years to retain accounting records (payments, ledger references, commissions). Null uses conservative default (10).</summary>
    public int? AccountingRetentionYears { get; set; }

    /// <summary>Optional override for guest registration card retention years. Null defers to FilingRetention for the active registration standard.</summary>
    public int? GuestRegistrationRetentionYears { get; set; }

    /// <summary>Years to retain dunning notices from issue date. Null uses conservative default (10).</summary>
    public int? DunningRetentionYears { get; set; }

    public string? Validate()
    {
        foreach (var years in new[] { InvoiceRetentionYears, AccountingRetentionYears, GuestRegistrationRetentionYears, DunningRetentionYears })
            if (years is < 0 or > 100)
                return "Retention periods must be whole numbers of years between 0 and 100.";
        return null;
    }
}

/// <summary>
/// Input context evaluated by every registered <see cref="IRetentionRuleProvider"/> for one record.
/// </summary>
public sealed record PrivacyRetentionContext(
    string Category,
    string RecordId,
    DateOnly? ReferenceDate = null,
    bool IsIssuedFinancialDocument = false,
    bool IsImmutableLedger = false,
    string? DocumentType = null,
    string? RegistrationStandard = null,
    string? CountryCode = null,
    SystemConfiguration? Configuration = null);

/// <summary>
/// One legal or operational hold preventing deletion of a record until a stated date.
/// </summary>
public sealed record PrivacyRetentionHold(
    string RuleId,
    string ProviderId,
    string Reason,
    string Action,
    DateOnly? RetainUntil = null,
    int? RetentionYears = null);

/// <summary>
/// Generic retention contract implemented by core defaults and optional country compliance add-ons.
/// Providers are evaluated synchronously on demand with an explicit date; no background timers are used.
/// </summary>
public interface IRetentionRuleProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    IReadOnlyList<PrivacyRetentionHold> Evaluate(PrivacyRetentionContext context, DateOnly asOfDate);
}

public sealed record PrivacyRetentionProviderInfoDto(
    string ProviderId,
    string DisplayName);

public sealed record PrivacyRetentionOverviewDto(
    int InvoiceRetentionYears,
    int AccountingRetentionYears,
    int? GuestRegistrationRetentionYears,
    int DunningRetentionYears,
    string? RegistrationStandard,
    List<PrivacyRetentionProviderInfoDto> Providers);

public sealed record PrivacySubjectMatchDto(
    string SubjectId,
    string SubjectKind,
    string? ClientId,
    string? DisplayName,
    string? Email,
    string? Phone,
    string? DocumentNumber,
    string? TaxCode,
    string? VatNumber,
    List<string> MatchedIn,
    int RelatedRecordCount);

public sealed record PrivacyClientFieldsDto(
    string? LastName = null,
    string? FirstName = null,
    string? Nickname = null,
    string? Gender = null,
    string? Title = null,
    string? Language = null,
    DateTime? DateOfBirth = null,
    string? BirthCity = null,
    string? BirthRegion = null,
    string? BirthNation = null,
    string? DocumentNumber = null,
    DateTime? DocumentExpiry = null,
    string? DocumentType = null,
    string? DocumentCity = null,
    string? DocumentRegion = null,
    string? DocumentNation = null,
    string? Nationality = null,
    string? SecondNationality = null,
    string? Nation = null,
    string? Region = null,
    string? City = null,
    string? Street = null,
    string? StreetNumber = null,
    string? PostalCode = null,
    List<string>? Phones = null,
    List<string>? Emails = null,
    string? TaxCode = null,
    string? VatNumber = null,
    string? Notes = null,
    Dictionary<string, string>? ComplianceFields = null);

public sealed record PrivacyDataLocationDto(
    string Category,
    string Collection,
    string RecordId,
    string Summary,
    DateOnly? ReferenceDate,
    List<string> PersonalFields,
    bool HasLegalHold,
    List<PrivacyRetentionHold> Holds,
    string ProposedEraseAction);

public sealed record PrivacyDataMapDto(
    string SubjectId,
    string SubjectKind,
    string? ClientId,
    string? DisplayName,
    DateTime GeneratedUtc,
    PrivacyClientFieldsDto? Client,
    List<PrivacyDataLocationDto> Locations,
    Dictionary<string, int> CountsByCategory,
    List<string> LinkReplicationNotes,
    bool PrivacyErased = false,
    string? AnonymousReference = null);

public sealed record PrivacyRectifyRequest(
    PrivacyClientFieldsDto Fields,
    string? Reason = null,
    string? RequestId = null);

public sealed record PrivacyRectifyResultDto(
    string SubjectId,
    string RequestId,
    List<string> UpdatedFields,
    int UpdatedPayerRecords,
    DateTime CompletedUtc);

public sealed record PrivacyEraseItemDto(
    string Category,
    string Collection,
    string RecordId,
    string Summary,
    string Action,
    List<PrivacyRetentionHold> Holds);

public sealed record PrivacyErasePreviewDto(
    string SubjectId,
    string? DisplayName,
    DateOnly AsOfDate,
    int DeleteCount,
    int AnonymizeCount,
    int RetainCount,
    int AlreadyErasedCount,
    List<PrivacyEraseItemDto> Items,
    List<string> Notes);

public sealed record PrivacyEraseRequest(
    bool Confirm,
    string? Reason = null,
    string? RequestId = null);

public sealed record PrivacyEraseResultDto(
    string SubjectId,
    string RequestId,
    DateTime CompletedUtc,
    int DeletedCount,
    int AnonymizedCount,
    int RetainedCount,
    int SkippedAlreadyErasedCount,
    bool IdempotentNoOp,
    List<PrivacyEraseItemDto> Items);

public sealed record PrivacyRequestLogDto(
    string Id,
    string Type,
    string SubjectId,
    string? SubjectSummary,
    DateOnly RequestedDate,
    DateOnly DueDate,
    string Status,
    bool IsOverdue,
    int DaysUntilDue,
    string? HandledBy,
    DateTime CreatedUtc,
    DateTime? CompletedUtc,
    string? ActionSummary,
    string? Notes);

public sealed record PrivacyRequestCreateDto(
    string Type,
    string SubjectId,
    string? SubjectSummary = null,
    DateOnly? RequestedDate = null,
    string? Notes = null);

public sealed record PrivacyRequestUpdateDto(
    string? Status = null,
    string? ActionSummary = null,
    string? Notes = null);
