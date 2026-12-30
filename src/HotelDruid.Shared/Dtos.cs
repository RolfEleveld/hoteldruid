namespace HotelDruid.Shared;

/// <summary>Full client DTO. Maps to HotelDruid 'clienti' table.</summary>
public record ClientDto(
    string? Id,
    string LastName,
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
    string? Nation = null,
    string? Region = null,
    string? City = null,
    string? Street = null,
    string? StreetNumber = null,
    string? PostalCode = null,
    string? Phone = null,
    string? Phone2 = null,
    string? Phone3 = null,
    string? Email = null,
    string? Email2 = null,
    string? Email3 = null,
    string? TaxCode = null,
    string? VatNumber = null,
    string? Notes = null,
    int? MaxOrderNumber = null,
    string? CompanionIds = null,
    string? DocumentsSent = null,
    DateTime? CreatedAt = null,
    string? HostCreated = null,
    int? CreatedBy = null
);
public record BookingDto(
    string? Id = null,
    int Year = 0,
    string? ClientId = null,
    string? RoomId = null,
    DateOnly? ArrivalDate = null,
    DateOnly? DepartureDate = null,
    string? Status = null,
    string? Notes = null,
    DateOnly? ActualArrivalDate = null,
    int? ActualGuestCount = null,
    double? PrepaidAmount = null,
    string? PrepaidMethod = null,
    string? PrepaidReference = null,
    DateOnly? ActualDepartureDate = null,
    int? ExpectedGuestCount = null,
    string? TariffId = null,
    string? PreAuthReference = null,
    string? PreAuthMethod = null,
    DateTime? SettlementDate = null,
    DateTime? DeletedAt = null,
    double? TariffTotalPrice = null,
    string? Source = null,
    string? ExternalReference = null,
    string? GroupCode = null,
    bool RoomFixed = false,
    string? ContinuedFromId = null,
    string? ContinuedToId = null,
    string? GroupName = null,
    DateTime? EntryTime = null,
    string? PrintedInvoiceNumber = null,
    string? IssuedInvoiceNumber = null,
    string? GuestFileStatus = null,
    string? GuestFileReceipt = null,
    decimal? OpenDue = null,
    string? BookerId = null,
    long? ConfirmationNumber = null,
    string? ConfirmationCode = null,
    /// <summary>Optional tag on a Maintenance booking: Maintenance, Renovation, or Issue. Empty legacy rows count as Maintenance.</summary>
    string? ClosureCategory = null,
    List<BookingPartyDto>? BillingParties = null,
    List<string>? BillingPayerIds = null,
    string? DefaultBillingPayerId = null
);

/// <summary>A stay found by confirmation code. The QR holds the printed code for the guest.</summary>
public record BookingConfirmationDto(
    string Code,
    string QrCode,
    BookingDto Booking
);

public record BookingMoveRequest(DateOnly FromDate, string RoomId, string? Reason, string? Note);

public record StayGroupDto(string? Id, string? Name, DateOnly? FirstArrival, DateOnly? LastDeparture, int RoomCount);

public record StayGroupRequest(string? Name);

public record BookingCostDto(
    string? Id = null,
    int Year = 0,
    string? BookingId = null,
    string? TariffId = null,
    double? Amount = null,
    string? Description = null
);

public record BookingGuestDto(
    string? Id = null,
    int Year = 0,
    string? BookingId = null,
    string? ClientId = null,
    int? GuestNumber = null,
    bool CoveredByLead = false,
    string? CardState = null
);

public record CancelledBookingDto(
    string? Id = null,
    int Year = 0,
    string? ClientId = null,
    string? RoomId = null,
    DateOnly? ArrivalDate = null,
    DateOnly? DepartureDate = null,
    string? Status = null,
    DateTime? CancelledAt = null,
    string? Notes = null,
    string? BookingId = null
);

public record ExpenseDto(
    string? Id = null,
    int Year = 0,
    string? CashRegisterId = null,
    double? Amount = null,
    string? Description = null,
    DateOnly? Date = null,
    DateTime? DeletedAt = null
);

public record MoneyHistoryDto(
    string? Id = null,
    int Year = 0,
    string? CashRegisterId = null,
    double? Amount = null,
    string? Type = null,
    string? Description = null,
    DateOnly? Date = null,
    string? ReversesId = null,
    string? ReversedById = null,
    string? Person = null,
    string? PaymentMethod = null,
    string? Currency = null,
    double? RunningCashTotal = null
);

/// <summary>One immutable financial movement on a booking.</summary>
public record BookingTransactionDto(
    string? BookingId,
    int Sequence,
    DateTime Timestamp,
    string? Type,
    decimal Amount,
    string? Description,
    string? AppliedTo,
    string? CreatedBy,
    string? Method = null,
    string? Reference = null
);

/// <summary>Request used to append a payment, deposit, refund, or adjustment.</summary>
public record BookingTransactionWriteDto(
    string? Type,
    decimal Amount,
    string? Description = null,
    string? AppliedTo = null,
    string? CreatedBy = null,
    DateTime? Timestamp = null,
    string? Method = null,
    string? Reference = null
);

/// <summary>One account in the hotel chart. The role is the ledger bucket. The code comes from the selected standard.</summary>
public record ChartAccountDto(
    string Code,
    string Name,
    string Group,
    string NormalBalance,
    string Description,
    string Role
);

/// <summary>One balanced line from the hotel general ledger.</summary>
public record LedgerLineDto(
    string? Id,
    string? JournalId,
    DateTime Timestamp,
    string? EntryType,
    string? BookingId,
    string? AccountCode,
    string? AccountGroup,
    decimal Debit,
    decimal Credit,
    string? CashRegisterId,
    string? PayerName,
    string? Description,
    string? SourceType,
    string? SourceId,
    string? CreatedBy = null,
    string? PrintedInvoiceNumber = null
);

/// <summary>Read-only financial position for one booking.</summary>
public record BookingFinanceSummaryDto(
    string BookingId,
    int Year,
    decimal StayTotal,
    decimal ExtraTotal,
    decimal ChargesTotal,
    decimal PrepaidAmount,
    decimal PaymentsTotal,
    decimal RefundsTotal,
    decimal DepositsHeld,
    decimal TotalDue,
    string Currency,
    string? TariffId,
    string? TariffName,
    int Nights
);

/// <summary>
/// Room/Apartment Data Transfer Object.
/// Maps to HotelDruid 'appartamenti' table.
/// 
/// Property Mapping (HotelDruid database → API):
/// - Name ← idappartamenti (PRIMARY KEY: Room identifier, e.g., "101", "Suite-A")
/// - FloorNumber ← numpiano (Physical floor, e.g., "1", "2", "Ground")
/// - Capacity ← maxoccupanti (Max occupants as INTEGER, e.g., 2, 4)
/// - HouseNumber ← numcasa (House/building section, e.g., "A", "B1")
/// - Priority ← priorita (Booking priority INTEGER, lower=higher priority)
/// - SecondaryPriority ← priorita2 (Bed assignment priority)
/// - HasBeds ← letto (VARCHAR(1), "S"=yes, "N"=no)
/// - NeighboringRooms ← app_vicini (Comma-separated IDs of adjacent rooms)
/// - Comments ← commento (Interior/metadata notes)
/// </summary>
public record RoomDto(
    string? Id, 
    string Name, 
    int Capacity, 
    string? FloorNumber = null,
    string? HouseNumber = null,
    int? Priority = null,
    int? SecondaryPriority = null,
    string? HasBeds = null,
    string? NeighboringRooms = null,
    string? Comments = null,
    string? Condition = null
);

// --- Layer 5: Communication/Integration DTOs ---

public record MessageDto(string? Id, string? MessageType, string? Status, string? Sender, string? Body, string? RecipientUserIds, DateTime? CreatedAt, DateTime? SeenAt);

public record ContractTemplateDto(string? Id, string? Type, int Number, string? Content, bool DeliverOnCheckIn = false);

public record NightAuditDto(
    DateOnly BusinessDate,
    bool Signed,
    DateTime? SignedAt,
    string? SignedBy,
    bool CashAgrees,
    bool BalancesReviewed,
    bool RoomsSeen,
    string? Note,
    string? CashTaken,
    string? RoomRevenue,
    string? OtherIncome,
    string? StillDue,
    string? Occupancy,
    string? Sold,
    List<string>? GuestFileGaps = null);

public record NightAuditSignRequest(bool CashAgrees, bool BalancesReviewed, bool RoomsSeen, string? Note);

