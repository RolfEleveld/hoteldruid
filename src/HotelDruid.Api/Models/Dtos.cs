using System.Collections.Generic;
using HotelDruid.Shared;

namespace HotelDruid.Api.Models;

// DTOs are now defined in HotelDruid.Shared.Dtos.cs for shared use between Client and API

/// <summary>
/// Internal storage model for rooms.
/// Explicit field definitions to avoid JSON deserialization defaults.
/// </summary>
public class RoomStorageModel
{
    public string? Name { get; set; }
    public int? Capacity { get; set; }
    public string? FloorNumber { get; set; }
    public string? HouseNumber { get; set; }
    public int? Priority { get; set; }
    public int? SecondaryPriority { get; set; }
    public string? HasBeds { get; set; }
    public string? NeighboringRooms { get; set; }
    public string? Comments { get; set; }
    /// <summary>Housekeeping condition: clean, dirty, blocked, or maintenance. Occupied and available are derived from stays.</summary>
    public string? Condition { get; set; }
}

public class AssetStorageModel
{
    public string? Name { get; set; }
    public string? Code { get; set; }
    public string? Description { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
}

public class WarehouseStorageModel
{
    public string? Name { get; set; }
    public string? Code { get; set; }
    public string? Description { get; set; }
    public string? FloorNumber { get; set; }
    public string? HouseNumber { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
}

public class InventoryStorageModel
{
    // Reference to Asset (id in assets collection)
    public string? AssetId { get; set; }

    // Either RoomId (appartamento) or WarehouseId (magazzino)
    public string? RoomId { get; set; }
    public string? WarehouseId { get; set; }

    public int Quantity { get; set; }
    public int? MinQuantityDefault { get; set; }
    public bool? RequiredOnCheckin { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
}

public record AssetDto(string? Id, string? Name, string? Code, string? Description, DateTime? CreatedAt);
public record WarehouseDto(string? Id, string? Name, string? Code, string? Description, string? FloorNumber, string? HouseNumber, DateTime? CreatedAt);
public record InventoryDto(string? Id, string? AssetId, string? RoomId, string? WarehouseId, int Quantity, int? MinQuantityDefault, bool? RequiredOnCheckin, DateTime? CreatedAt);

/// <summary>
/// Room-rate tariff (e.g. rack rate, weekend rate, week rate). Extensible via TargetType
/// so the same model can later apply to amenities/services, not just rooms.
/// </summary>
public class TariffStorageModel
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    /// <summary>"AnyDay" (rack rate), "Weekdays" (specific days of week), "MinStay" (week/month rate by length of stay), or "MinGuests" (surcharge rate once guest count reaches a threshold).</summary>
    public string? ApplicabilityMode { get; set; }
    /// <summary>Bitmask: Mon=1, Tue=2, Wed=4, Thu=8, Fri=16, Sat=32, Sun=64. Used when ApplicabilityMode == "Weekdays".</summary>
    public int? WeekdaysMask { get; set; }
    /// <summary>Minimum nights required for this rate to apply. Used when ApplicabilityMode == "MinStay".</summary>
    public int? MinNights { get; set; }
    /// <summary>Minimum guest count required for this rate to apply. Used when ApplicabilityMode == "MinGuests".</summary>
    public int? MinGuestCount { get; set; }
    /// <summary>Stored unit price: per night when Daily, per week when Weekly, per month when Monthly.</summary>
    public double PricePerNight { get; set; }
    /// <summary>Extra-person charge per night, for Daily, Weekly, and Monthly tariffs.</summary>
    public double? PricePerPerson { get; set; }
    /// <summary>Higher priority wins when multiple tariffs could apply to the same day.</summary>
    public int Priority { get; set; }
    /// <summary>Weekdays on which the stay may start. Same bits as WeekdaysMask. Empty or 0 means any day.</summary>
    public int? ArrivalDaysMask { get; set; }
    /// <summary>Longest stay in nights. Empty means no maximum.</summary>
    public int? MaxNights { get; set; }
    /// <summary>Daily (default), Weekly, or Monthly. Existing tariffs without this field are Daily.</summary>
    public string? RateUnit { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Type of entity this tariff targets. Currently only "Room"; reserved for future "Amenity"/"Service".</summary>
    public string TargetType { get; set; } = "Room";
    public DateTime? CreatedAt { get; set; }
    /// <summary>Cancellation and no-show guideline for this rate. Empty uses the property default.</summary>
    public HotelDruid.Shared.CancellationPolicyDto? CancellationPolicy { get; set; }
}

public class TariffAssignmentStorageModel
{
    public string? TariffId { get; set; }
    /// <summary>Type of the assigned target. Currently only "Room"; reserved for future "Amenity"/"Service".</summary>
    public string TargetType { get; set; } = "Room";
    public string? TargetId { get; set; }
    public DateTime? CreatedAt { get; set; }
}

public class TariffSeasonStorageModel
{
    public string? TariffId { get; set; }
    public string? Name { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    /// <summary>"FixedOverride" (replace price), "PercentageAdjustment" (+/-% of base price), or "AmountAdjustment" (+/- flat amount).</summary>
    public string? AdjustmentType { get; set; }
    public double Value { get; set; }
    public DateTime? CreatedAt { get; set; }
}

public record TariffDto(
    string? Id,
    string Name,
    string? Description,
    string ApplicabilityMode,
    int? WeekdaysMask,
    int? MinNights,
    double PricePerNight,
    double? PricePerPerson,
    int Priority,
    bool IsActive,
    string TargetType,
    DateTime? CreatedAt,
    int? MinGuestCount = null,
    int? ArrivalDaysMask = null,
    int? MaxNights = null,
    string RateUnit = "Daily",
    HotelDruid.Shared.CancellationPolicyDto? CancellationPolicy = null
);

public record TariffAssignmentDto(string? Id = null, string? TariffId = null, string TargetType = "Room", string? TargetId = null, DateTime? CreatedAt = null);

public record TariffSeasonDto(string? Id, string? TariffId, string? Name, DateOnly StartDate, DateOnly EndDate, string AdjustmentType, double Value, DateTime? CreatedAt);

// --- Layer 1: Configuration entities ---

public class CashRegisterStorageModel
{
    public string? Name { get; set; }
    public string? Status { get; set; }
    public string? Code { get; set; }
    public string? Description { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
}

public class UserGroupStorageModel
{
    public string? Name { get; set; }
}

/// <summary>
/// Internal storage model for users.
/// PasswordHash and Salt are stored but NEVER returned in API responses.
/// The default admin user (id=1, username='admin') is seeded by PHP HotelDruid on install.
/// </summary>
public class UserStorageModel
{
    public string? Username { get; set; }
    public string? PasswordHash { get; set; }
    public string? Salt { get; set; }
    public string? PasswordType { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
}

public class SettingStorageModel
{
    public string? Key { get; set; }
    public int? UserId { get; set; }
    public string? StringValue { get; set; }
    public int? NumericValue { get; set; }
}

public record CashRegisterDto(string? Id, string? Name, string? Status, string? Code, string? Description, DateTime? CreatedAt);
public record UserGroupDto(string? Id, string? Name);

/// <summary>Read-only user DTO — never contains password or salt.</summary>
public record UserDto(string? Id, string? Username, string? PasswordType, DateTime? CreatedAt);

/// <summary>Write DTO for user create/update — accepts password in plaintext for hashing server-side.</summary>
public record UserWriteDto(string? Username, string? Password, string? PasswordType);

public record SettingDto(string? Key, int? UserId, string? StringValue, int? NumericValue);

// --- Layer 2: Guest and User management ---

public class ClientStorageModel
{
    public string? LastName { get; set; }
    public string? FirstName { get; set; }
    public string? Nickname { get; set; }
    public string? Gender { get; set; }
    public string? Title { get; set; }
    public string? Language { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string? BirthCity { get; set; }
    public string? BirthRegion { get; set; }
    public string? BirthNation { get; set; }
    public string? DocumentNumber { get; set; }
    public DateTime? DocumentExpiry { get; set; }
    public string? DocumentType { get; set; }
    public string? DocumentCity { get; set; }
    public string? DocumentRegion { get; set; }
    public string? DocumentNation { get; set; }
    public string? Nationality { get; set; }
    public string? Nation { get; set; }
    public string? Region { get; set; }
    public string? City { get; set; }
    public string? Street { get; set; }
    public string? StreetNumber { get; set; }
    public string? PostalCode { get; set; }
    public List<string>? Phones { get; set; }
    public List<string>? Emails { get; set; }
    public string? Phone { get; set; }
    public string? Phone2 { get; set; }
    public string? Phone3 { get; set; }
    public string? Email { get; set; }
    public string? Email2 { get; set; }
    public string? Email3 { get; set; }
    public string? TaxCode { get; set; }
    public string? VatNumber { get; set; }
    /// <summary>Percent an agency or company keeps. Empty means no commission. This is the PHP commissioni field.</summary>
    public decimal? CommissionPercent { get; set; }
    /// <summary>Percent taken off the room total before the commission is worked out.</summary>
    public decimal? DiscountPercent { get; set; }
    public string? Notes { get; set; }
    public int? MaxOrderNumber { get; set; }
    public string? CompanionIds { get; set; }
    public string? DocumentsSent { get; set; }
    public string? SecondNationality { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
    public bool PrivacyErased { get; set; }
    public DateTime? PrivacyErasedUtc { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AnonymousReference { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? ComplianceFields { get; set; }
}

public class UserPrivilegeStorageModel
{
    public int? UserId { get; set; }
    public int? Year { get; set; }
    public string? AllowedRules { get; set; }
    public string? AllowedTariffs { get; set; }
    public string? AllowedExtraCosts { get; set; }
    public string? AllowedContracts { get; set; }
    public string? AllowedCashRegisters { get; set; }
    public string? PaymentCashRegister { get; set; }
    public string? BookingInsertPriv { get; set; }
    public string? BookingModifyPriv { get; set; }
    public string? PersonalSettingsPriv { get; set; }
    public string? ClientInsertPriv { get; set; }
    public string? ClientPrefix { get; set; }
    public string? CostInsertPriv { get; set; }
    public string? ViewTablePriv { get; set; }
    public string? TariffInsertPriv { get; set; }
    public string? RuleInsertPriv { get; set; }
    public string? MessagePriv { get; set; }
    public string? InventoryPriv { get; set; }
}

public class UserRelationStorageModel
{
    public int? UserId { get; set; }
    public int? NationId { get; set; }
    public int? RegionId { get; set; }
    public int? CityId { get; set; }
    public int? DocumentTypeId { get; set; }
    public int? FamilyRelationshipId { get; set; }
    public int? SuperiorId { get; set; }
    public int? IsDefault { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
}

public class GroupMembershipStorageModel
{
    public int? UserId { get; set; }
    public int? GroupId { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? HostCreated { get; set; }
    public int? CreatedBy { get; set; }
}

public record ClientFullDto(string? Id, string? LastName, string? FirstName, string? Nickname, string? Gender, string? Title, string? Language, DateTime? DateOfBirth, string? BirthCity, string? BirthRegion, string? BirthNation, string? DocumentNumber, DateTime? DocumentExpiry, string? DocumentType, string? DocumentCity, string? DocumentRegion, string? DocumentNation, string? Nationality, string? Nation, string? Region, string? City, string? Street, string? StreetNumber, string? PostalCode, string? Phone, string? Phone2, string? Phone3, string? Email, string? Email2, string? Email3, string? TaxCode, string? VatNumber, string? Notes, int? MaxOrderNumber, string? CompanionIds, string? DocumentsSent, DateTime? CreatedAt, string? HostCreated, int? CreatedBy, List<string>? Phones = null, List<string>? Emails = null, string? SecondNationality = null, decimal? CommissionPercent = null, decimal? DiscountPercent = null, Dictionary<string, string>? ComplianceFields = null);

public record UserPrivilegeDto(string? Id, int? UserId, int? Year, string? AllowedRules, string? AllowedTariffs, string? AllowedExtraCosts, string? AllowedContracts, string? AllowedCashRegisters, string? PaymentCashRegister, string? BookingInsertPriv, string? BookingModifyPriv, string? PersonalSettingsPriv, string? ClientInsertPriv, string? ClientPrefix, string? CostInsertPriv, string? ViewTablePriv, string? TariffInsertPriv, string? RuleInsertPriv, string? MessagePriv, string? InventoryPriv);

public record UserRelationDto(string? Id, int? UserId, int? NationId, int? RegionId, int? CityId, int? DocumentTypeId, int? FamilyRelationshipId, int? SuperiorId, int? IsDefault, DateTime? CreatedAt, string? HostCreated, int? CreatedBy);

public record GroupMembershipDto(string? Id, int? UserId, int? GroupId, DateTime? CreatedAt, string? HostCreated, int? CreatedBy);

// --- Layer 3: Year-scoped Entities ---

public class PeriodStorageModel
{
    public int Year { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public double? Tariff1 { get; set; }
    public double? Tariff1PerPerson { get; set; }
    public double? Tariff2 { get; set; }
    public double? Tariff2PerPerson { get; set; }
    public double? Tariff3 { get; set; }
    public double? Tariff3PerPerson { get; set; }
    public double? Tariff4 { get; set; }
    public double? Tariff4PerPerson { get; set; }
    public double? Tariff5 { get; set; }
    public double? Tariff5PerPerson { get; set; }
    public double? Tariff6 { get; set; }
    public double? Tariff6PerPerson { get; set; }
    public double? Tariff7 { get; set; }
    public double? Tariff7PerPerson { get; set; }
    public double? Tariff8 { get; set; }
    public double? Tariff8PerPerson { get; set; }
    public double? Tariff9 { get; set; }
    public double? Tariff9PerPerson { get; set; }
    public double? Tariff10 { get; set; }
    public double? Tariff10PerPerson { get; set; }
    public double? Tariff11 { get; set; }
    public double? Tariff11PerPerson { get; set; }
    public double? Tariff12 { get; set; }
    public double? Tariff12PerPerson { get; set; }
}

public class ExtraCostStorageModel
{
    public int Year { get; set; }
    public string? ExtraCostName { get; set; }
    public string? CostType { get; set; }
    public double? BaseValue { get; set; }
    public double? PercentageValue { get; set; }
    public double? TaxPercentage { get; set; }
    public string? Category { get; set; }
    public int? NumberLimit { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public string? Tariff1 { get; set; }
    public string? Tariff2 { get; set; }
    public string? Tariff3 { get; set; }
    public string? Tariff4 { get; set; }
    public string? Tariff5 { get; set; }
    public string? Tariff6 { get; set; }
    public string? Tariff7 { get; set; }
    public string? Tariff8 { get; set; }
    public string? Tariff9 { get; set; }
    public string? Tariff10 { get; set; }
    public string? Tariff11 { get; set; }
    public string? Tariff12 { get; set; }
    public string? AssignmentRules { get; set; }
}

public class AssignmentRuleStorageModel
{
    public int Year { get; set; }
    public string? RoomOrAgency { get; set; }
    public string? ClosedTariff { get; set; }
    public string? TariffPerRoom { get; set; }
    public int? StartPeriodId { get; set; }
    public int? EndPeriodId { get; set; }
    public string? Reason1 { get; set; }
    public string? Reason2 { get; set; }
    public string? Reason3 { get; set; }
    public string? Reason4 { get; set; }
    public string? Reason5 { get; set; }
}

public record PeriodDto(string? Id, int Year, DateOnly? StartDate, DateOnly? EndDate,
    double? Tariff1, double? Tariff1PerPerson,
    double? Tariff2, double? Tariff2PerPerson,
    double? Tariff3, double? Tariff3PerPerson,
    double? Tariff4, double? Tariff4PerPerson,
    double? Tariff5, double? Tariff5PerPerson,
    double? Tariff6, double? Tariff6PerPerson,
    double? Tariff7, double? Tariff7PerPerson,
    double? Tariff8, double? Tariff8PerPerson,
    double? Tariff9, double? Tariff9PerPerson,
    double? Tariff10, double? Tariff10PerPerson,
    double? Tariff11, double? Tariff11PerPerson,
    double? Tariff12, double? Tariff12PerPerson);

public record ExtraCostDto(string? Id, int Year, string? ExtraCostName, string? CostType, double? BaseValue, double? PercentageValue, double? TaxPercentage, string? Category, int? NumberLimit, DateOnly? ValidFrom = null, DateOnly? ValidUntil = null);

public record AssignmentRuleDto(string? Id, int Year, string? RoomOrAgency, string? ClosedTariff, string? TariffPerRoom, int? StartPeriodId, int? EndPeriodId, string? Reason1);

// --- Layer 4: Transactional entity storage models ---

public class BookingStorageModel
{
    public int Year { get; set; }
    public string? ClientId { get; set; }
    /// <summary>Who receives the invoice. Empty means the guest on the stay.</summary>
    public string? BookerId { get; set; }
    public string? RoomId { get; set; }
    public DateOnly? ArrivalDate { get; set; }
    public DateOnly? DepartureDate { get; set; }
    public string? Status { get; set; }
    public string? Notes { get; set; }
    public DateOnly? ActualArrivalDate { get; set; }
    public DateOnly? ActualDepartureDate { get; set; }
    public int? ActualGuestCount { get; set; }
    public double? PrepaidAmount { get; set; }
    public string? PrepaidMethod { get; set; }
    public string? PrepaidReference { get; set; }
    /// <summary>Guest count known at booking time, before arrival. Drives the initial tariff resolution.</summary>
    public int? ExpectedGuestCount { get; set; }
    /// <summary>Tariff resolved for this booking; recomputed whenever room/dates/guest count change.</summary>
    public string? TariffId { get; set; }
    public double? TariffTotalPrice { get; set; }
    /// <summary>Where the booking came from: desk, phone, email, homepage, or a channel name.</summary>
    public string? Source { get; set; }
    /// <summary>The channel's own reservation number.</summary>
    public string? ExternalReference { get; set; }
    /// <summary>Room stay index on a multi-room channel reservation. Empty for a single-room stay.</summary>
    public int? ChannelRoomIndex { get; set; }
    /// <summary>Booking.com room reservation id, used when reporting a no-show for one room.</summary>
    public string? ChannelRoomReference { get; set; }
    /// <summary>Shared by every room that must be confirmed together. This is the party id, not the name.</summary>
    public string? GroupCode { get; set; }
    /// <summary>The party name printed for the desk. A later party can use the same name and a different id.</summary>
    public string? GroupName { get; set; }
    /// <summary>The guest asked for this room. A later assignment must not move it.</summary>
    public bool RoomFixed { get; set; }
    /// <summary>The booking this stay continues from, when the guest moved rooms.</summary>
    public string? ContinuedFromId { get; set; }
    /// <summary>The booking this stay continues into, when the guest moved rooms.</summary>
    public string? ContinuedToId { get; set; }
    public string? PreAuthReference { get; set; }
    public string? PreAuthMethod { get; set; }
    public DateTime? SettlementDate { get; set; }
    /// <summary>Set when the working lists hide this booking because the ledger still cites it.</summary>
    public DateTime? DeletedAt { get; set; }
    public DateTime? EntryTime { get; set; }
    /// <summary>Invoice number printed in the previous hotel.</summary>
    public string? PrintedInvoiceNumber { get; set; }
    /// <summary>Invoice number issued by a print made here.</summary>
    public string? IssuedInvoiceNumber { get; set; }
    /// <summary>Receipt number issued here, when the house numbers receipts.</summary>
    public string? IssuedReceiptNumber { get; set; }
    public string? GuestFileStatus { get; set; }
    public string? GuestFileReceipt { get; set; }
    /// <summary>Running confirmation number, unique in this hotel and never reused. Encoded as the Base58 XXX-XXX code.</summary>
    public long? ConfirmationNumber { get; set; }
    /// <summary>Optional tag on a Maintenance booking: Maintenance, Renovation, or Issue. Empty legacy rows count as Maintenance. Details stay in Notes.</summary>
    public string? ClosureCategory { get; set; }
    /// <summary>Payers this booking can bill. Empty means the guest.</summary>
    public List<string>? BillingPayerIds { get; set; }
    /// <summary>Default payer for the booking folio. Empty means the guest.</summary>
    public string? DefaultBillingPayerId { get; set; }
    /// <summary>Role map for guest, booker, payer, and invoice recipient. Absent means the main guest holds every role.</summary>
    public List<BookingPartyStorage>? BillingParties { get; set; }
    /// <summary>Cancellation guideline copied at booking time. Later tariff edits do not rewrite it.</summary>
    public HotelDruid.Shared.CancellationPolicyDto? CancellationPolicy { get; set; }
    /// <summary>Where the snapshot came from: channel, tariff, or property.</summary>
    public string? CancellationPolicySource { get; set; }
    /// <summary>Penalty kept after cancel, no-show, or late arrival.</summary>
    public decimal? PolicyPenaltyAmount { get; set; }
    public decimal PolicyCityTaxCredit { get; set; }
    /// <summary>Cancel, NoShow, or LateArrival once a policy outcome is stored.</summary>
    public string? PolicyOutcome { get; set; }
    /// <summary>Administrator override of the computed penalty, when one was logged.</summary>
    public decimal? PolicyOverrideAmount { get; set; }
    public string? PolicyOverrideReason { get; set; }
    public string? PolicyOverrideBy { get; set; }
    /// <summary>Stay charge at booking time, kept so a later penalty can prorate commission.</summary>
    public double? OriginalStayAmount { get; set; }
}

public sealed class BookingPartyStorage
{
    public string? Role { get; set; }
    public string? ClientId { get; set; }
    public string? PayerId { get; set; }
}

public class StayGroupStorageModel
{
    public string? Name { get; set; }
}

public class NightAuditStorageModel
{
    public DateOnly BusinessDate { get; set; }
    public DateTime SignedAt { get; set; }
    public string? SignedBy { get; set; }
    public bool CashAgrees { get; set; }
    public bool BalancesReviewed { get; set; }
    public bool RoomsSeen { get; set; }
    public string? Note { get; set; }
    public string? CashTaken { get; set; }
    public string? RoomRevenue { get; set; }
    public string? OtherIncome { get; set; }
    public string? StillDue { get; set; }
    public string? Occupancy { get; set; }
    public string? Sold { get; set; }
    public List<string>? GuestFileGaps { get; set; }
}

public class BookingCostStorageModel
{
    public int Year { get; set; }
    public string? BookingId { get; set; }
    public string? TariffId { get; set; }
    public double? Amount { get; set; }
    public string? Description { get; set; }
    /// <summary>Set when the working list hides this extra because its charge is still on the ledger.</summary>
    public DateTime? DeletedAt { get; set; }
}

public class BookingGuestStorageModel
{
    public int Year { get; set; }
    public string? BookingId { get; set; }
    public string? ClientId { get; set; }
    public int? GuestNumber { get; set; }
    public bool CoveredByLead { get; set; }
    /// <summary>printed, checked, or filed. The card itself stays on paper.</summary>
    public string? CardState { get; set; }
}

public class CancelledBookingStorageModel
{
    public int Year { get; set; }
    public string? ClientId { get; set; }
    public string? RoomId { get; set; }
    public DateOnly? ArrivalDate { get; set; }
    public DateOnly? DepartureDate { get; set; }
    public string? Status { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? Notes { get; set; }
    /// <summary>The booking id the ledger cites. The archive row itself has its own id.</summary>
    public string? BookingId { get; set; }
}

public class ExpenseStorageModel
{
    public int Year { get; set; }
    public string? CashRegisterId { get; set; }
    public double? Amount { get; set; }
    public string? Description { get; set; }
    public DateOnly? Date { get; set; }
    public DateTime? DeletedAt { get; set; }
}

public class PosSaleStorageModel
{
    public int Year { get; set; }
    public DateOnly? Date { get; set; }
    public string? Description { get; set; }
    public double? Amount { get; set; }
    public string? Settlement { get; set; }
    public string? BookingId { get; set; }
    public string? ClientId { get; set; }
    public string? CashRegisterId { get; set; }
    public string? PaymentMethod { get; set; }
    public string? Currency { get; set; }
    public string? Person { get; set; }
    public double? RunningCashTotal { get; set; }
    public string? ExtraCostId { get; set; }
    public string? BookingCostId { get; set; }
    public string? EntryType { get; set; }
    public string? DebitAccount { get; set; }
    public string? CreditAccount { get; set; }
    public string? ReversesId { get; set; }
    public string? ReversedById { get; set; }
    public string? ArticleId { get; set; }
    public int? Units { get; set; }
}

public record PosSaleDto(
    string? Id = null,
    int Year = 0,
    DateOnly? Date = null,
    string? Description = null,
    double? Amount = null,
    string? Settlement = null,
    string? BookingId = null,
    string? ClientId = null,
    string? CashRegisterId = null,
    string? PaymentMethod = null,
    string? Currency = null,
    string? Person = null,
    double? RunningCashTotal = null,
    string? ExtraCostId = null,
    string? BookingCostId = null,
    string? EntryType = null,
    string? DebitAccount = null,
    string? CreditAccount = null,
    string? ReversesId = null,
    string? ReversedById = null,
    string? ArticleId = null,
    int? Units = null);

public class MoneyHistoryStorageModel
{
    public int Year { get; set; }
    public string? CashRegisterId { get; set; }
    public double? Amount { get; set; }
    public string? Type { get; set; }
    public string? Description { get; set; }
    public DateOnly? Date { get; set; }
    public string? ReversesId { get; set; }
    public string? ReversedById { get; set; }
    public string? Person { get; set; }
    public string? PaymentMethod { get; set; }
    public string? Currency { get; set; }
    public double? RunningCashTotal { get; set; }
}

// --- Layer 5: Communication/Integration entities ---

public class MessageStorageModel
{
    public string? MessageType { get; set; }
    public string? Status { get; set; }
    public string? RecipientUserIds { get; set; }
    public string? SeenByUserIds { get; set; }
    public DateTime? SeenAt { get; set; }
    public string? Sender { get; set; }
    public string? Body { get; set; }
    public Dictionary<string, string?>? ExtraData { get; set; }
    public DateTime? CreatedAt { get; set; }
}

public class ContractTemplateStorageModel
{
    public int Number { get; set; }
    public string? Type { get; set; }
    public string? Content { get; set; }
    public bool DeliverOnCheckIn { get; set; }
}

