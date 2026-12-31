namespace HotelDruid.Shared;

/// <summary>One folio on a booking or a group. Each folio has its own payer and invoices on its own.</summary>
public record BillingFolioDto(
    string? Id = null,
    string? BookingId = null,
    int Year = 0,
    string? GroupKey = null,
    string? PayerId = null,
    string? PayerKind = null,
    string? Name = null,
    bool IsDefault = false,
    decimal ChargeTotal = 0,
    decimal UninvoicedTotal = 0,
    List<BillingChargeDto>? Charges = null);

public record BillingChargeDto(
    string? Id = null,
    string? FolioId = null,
    string? BookingId = null,
    string? JournalId = null,
    string? ChargeKind = null,
    string? Description = null,
    decimal Net = 0,
    decimal Tax = 0,
    decimal Gross = 0,
    decimal TaxRate = 0,
    bool CityTax = false,
    string? InvoicedDocumentId = null,
    string? SplitParentId = null);

public record BillingFolioWriteDto(
    string? BookingId = null,
    int Year = 0,
    string? GroupKey = null,
    string? PayerId = null,
    string? Name = null);

public record BillingChargeMoveRequest(
    string? TargetFolioId = null,
    string? ChargeKind = null,
    string? ChargeId = null,
    decimal? Amount = null,
    decimal? Percent = null,
    string? IdempotencyKey = null);

public record BillingDebtorDto(
    string? Id = null,
    string? PayerId = null,
    string? Kind = null,
    string? Name = null,
    int PaymentTermsDays = 14,
    decimal Balance = 0,
    decimal Current = 0,
    decimal Days30 = 0,
    decimal Days60 = 0,
    decimal Days90 = 0,
    string? Language = null,
    string? Currency = null);

public record BillingDebtorWriteDto(
    int? PaymentTermsDays = null);

public record BillingOpenItemDto(
    string? InvoiceId = null,
    string? DebtorId = null,
    string? Number = null,
    DateOnly? IssueDate = null,
    DateOnly? DueDate = null,
    decimal OriginalAmount = 0,
    decimal OpenAmount = 0,
    string? BookingId = null,
    int Year = 0,
    List<BillingAllocationDto>? Allocations = null);

public record BillingAllocationDto(
    string? InvoiceId = null,
    string? PaymentId = null,
    string? CreditNoteId = null,
    decimal Amount = 0,
    DateTime? AllocatedUtc = null);

public record BillingDebtorPaymentDto(
    string? Id = null,
    string? DebtorId = null,
    decimal Amount = 0,
    decimal Unallocated = 0,
    string? Method = null,
    string? Reference = null,
    DateTime? PostedUtc = null,
    string? IdempotencyKey = null,
    List<BillingAllocationDto>? Allocations = null);

public record BillingDebtorPaymentRequest(
    decimal Amount = 0,
    string? Method = null,
    string? Reference = null,
    string? IdempotencyKey = null,
    List<BillingAllocationDto>? Allocations = null,
    string? CreatedBy = null);

public record BillingAllocateRequest(
    List<BillingAllocationDto>? Allocations = null,
    string? IdempotencyKey = null);

public record BillingAgingDto(
    decimal Current = 0,
    decimal Days30 = 0,
    decimal Days60 = 0,
    decimal Days90 = 0,
    decimal Total = 0);

public static class BillingAging
{
    /// <summary>Current is not yet due. Then 1–30, 31–60, and 61+ days after the due date.</summary>
    public static string Bucket(DateOnly dueDate, DateOnly asOf)
    {
        var days = asOf.DayNumber - dueDate.DayNumber;
        if (days <= 0) return "current";
        if (days <= 30) return "30";
        if (days <= 60) return "60";
        return "90";
    }
}

public static class BillingDebtorKind
{
    public static bool IsDebtor(string? kind)
        => string.Equals(kind, BillingPartyKind.Company, StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, BillingPartyKind.TravelAgency, StringComparison.OrdinalIgnoreCase);
}
