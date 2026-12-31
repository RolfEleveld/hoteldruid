namespace HotelDruid.Api.Models;

public sealed class BillingPayerStorage
{
    public string? Kind { get; set; }
    public string? ClientId { get; set; }
    public string? ChannelCode { get; set; }
    public string? Name { get; set; }
    public string? Street { get; set; }
    public string? StreetNumber { get; set; }
    public string? PostalCode { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? Country { get; set; }
    public string? VatNumber { get; set; }
    public string? TaxId { get; set; }
    public string? CodiceFiscale { get; set; }
    public string? SdiCode { get; set; }
    public string? Pec { get; set; }
    public string? Nif { get; set; }
    public string? Language { get; set; }
    public string? Currency { get; set; }
}

public sealed class BillingLineStorage
{
    public string? Description { get; set; }
    public decimal Quantity { get; set; } = 1;
    public decimal UnitAmount { get; set; }
    public decimal Net { get; set; }
    public decimal Tax { get; set; }
    public decimal Gross { get; set; }
    public string? TaxCategory { get; set; }
    public decimal TaxRate { get; set; }
    public string? ExemptionReason { get; set; }
    public bool CityTax { get; set; }
    public decimal BaseNet { get; set; }
    public decimal BaseTax { get; set; }
    public decimal BaseGross { get; set; }
    public string? ChargeKind { get; set; }
    public string? ChargeId { get; set; }
}

public sealed class BillingTaxBreakdownStorage
{
    public string? TaxCategory { get; set; }
    public decimal TaxRate { get; set; }
    public decimal Net { get; set; }
    public decimal Tax { get; set; }
    public decimal Gross { get; set; }
    public string? ExemptionReason { get; set; }
    public bool CityTax { get; set; }
    public decimal BaseNet { get; set; }
    public decimal BaseTax { get; set; }
    public decimal BaseGross { get; set; }
}

public sealed class BillingPartySnapshotStorage
{
    public string? Name { get; set; }
    public string? Street { get; set; }
    public string? StreetNumber { get; set; }
    public string? PostalCode { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? Country { get; set; }
    public string? VatNumber { get; set; }
    public string? TaxId { get; set; }
    public string? CodiceFiscale { get; set; }
    public string? SdiCode { get; set; }
    public string? Pec { get; set; }
    public string? Nif { get; set; }
    public string? Language { get; set; }
    public string? Email { get; set; }
    public string? Kind { get; set; }
}

/// <summary>Working copy of a billing document. Issued copies keep the header; the frozen figures live in billing_issued.</summary>
public sealed class BillingDocumentStorage
{
    public string? Type { get; set; }
    public string? State { get; set; }
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? FolioId { get; set; }
    public string? PropertyId { get; set; }
    public int FiscalYear { get; set; }
    public string? PayerId { get; set; }
    public string? Number { get; set; }
    public string? RelatedDocumentId { get; set; }
    public string? RelationType { get; set; }
    public string? Currency { get; set; }
    public string? BaseCurrency { get; set; }
    public decimal ExchangeRate { get; set; } = 1;
    public int CurrencyDecimals { get; set; } = 2;
    public decimal NetTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal CityTaxTotal { get; set; }
    public decimal GrossTotal { get; set; }
    public decimal BaseNetTotal { get; set; }
    public decimal BaseTaxTotal { get; set; }
    public decimal BaseGrossTotal { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? IssuedUtc { get; set; }
    public string? IssuedBy { get; set; }
    public string? IdempotencyKey { get; set; }
    public BillingPartySnapshotStorage? Payer { get; set; }
    public BillingPartySnapshotStorage? Seller { get; set; }
    public List<BillingLineStorage> Lines { get; set; } = [];
    public List<BillingTaxBreakdownStorage> TaxBreakdown { get; set; } = [];
    public decimal PrepaidAmount { get; set; }
    public DateOnly? ArrivalDate { get; set; }
    public DateOnly? DepartureDate { get; set; }
    public bool PayerExplicit { get; set; }
    public BillingPartySnapshotStorage? InvoiceRecipient { get; set; }
    public string? GroupKey { get; set; }
    public List<string>? BookingIds { get; set; }
    public string? RelatedNumber { get; set; }
    public decimal CommissionAmount { get; set; }
    public string? CommissionChannel { get; set; }
    public decimal CreditedAmount { get; set; }
    public DateOnly? DueDate { get; set; }
    public int PaymentTermsDays { get; set; }
    public string? DebtorId { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal DeductedAmount { get; set; }
    public List<BillingPrepaymentDeductionStorage> PrepaymentDeductions { get; set; } = [];
}

public sealed class BillingPrepaymentDeductionStorage
{
    public string? PrepaymentDocumentId { get; set; }
    public string? PrepaymentNumber { get; set; }
    public decimal Net { get; set; }
    public decimal Tax { get; set; }
    public decimal Gross { get; set; }
    public decimal TaxRate { get; set; }
    public string? TaxCategory { get; set; }
}

public sealed class BillingPrepaymentPaymentStorage
{
    public string? DocumentId { get; set; }
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? FolioId { get; set; }
    public string? DebtorId { get; set; }
    public decimal Amount { get; set; }
    public string? Method { get; set; }
    public string? Reference { get; set; }
    public DateTime PostedUtc { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? CreatedBy { get; set; }
}

/// <summary>Immutable issued snapshot. Written once. Later reads never rebuild it from the live folio.</summary>
public sealed class BillingIssuedSnapshotStorage
{
    public string? DocumentId { get; set; }
    public string? Type { get; set; }
    public string? Number { get; set; }
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? FolioId { get; set; }
    public string? PropertyId { get; set; }
    public int FiscalYear { get; set; }
    public string? RelatedDocumentId { get; set; }
    public string? RelationType { get; set; }
    public string? Currency { get; set; }
    public string? BaseCurrency { get; set; }
    public decimal ExchangeRate { get; set; } = 1;
    public int CurrencyDecimals { get; set; } = 2;
    public decimal NetTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal CityTaxTotal { get; set; }
    public decimal GrossTotal { get; set; }
    public decimal BaseNetTotal { get; set; }
    public decimal BaseTaxTotal { get; set; }
    public decimal BaseGrossTotal { get; set; }
    public DateTime IssuedUtc { get; set; }
    public string? IssuedBy { get; set; }
    public BillingPartySnapshotStorage? Payer { get; set; }
    public BillingPartySnapshotStorage? Seller { get; set; }
    public List<BillingLineStorage> Lines { get; set; } = [];
    public List<BillingTaxBreakdownStorage> TaxBreakdown { get; set; } = [];
    public decimal PrepaidAmount { get; set; }
    public DateOnly? ArrivalDate { get; set; }
    public DateOnly? DepartureDate { get; set; }
    public BillingPartySnapshotStorage? InvoiceRecipient { get; set; }
    public string? GroupKey { get; set; }
    public List<string>? BookingIds { get; set; }
    public string? RelatedNumber { get; set; }
    public decimal CommissionAmount { get; set; }
    public string? CommissionChannel { get; set; }
    public DateOnly? DueDate { get; set; }
    public int PaymentTermsDays { get; set; }
    public string? DebtorId { get; set; }
    public List<BillingPrepaymentDeductionStorage> PrepaymentDeductions { get; set; } = [];
}

public sealed class GroupFolioStorage
{
    public string? GroupKey { get; set; }
    public string? GroupCode { get; set; }
    public string? GroupName { get; set; }
    public string? Channel { get; set; }
    public string? ExternalReference { get; set; }
    public string? LeadBookingId { get; set; }
    public int Year { get; set; }
    public string? ExtrasRouting { get; set; }
    public List<BookingPartyStorage>? Parties { get; set; }
    public string? PayerId { get; set; }
}

public sealed class ChannelCommissionStorage
{
    public string? GroupKey { get; set; }
    public string? Channel { get; set; }
    public string? ExternalReference { get; set; }
    public decimal BaseAmount { get; set; }
    public decimal RemainingBase { get; set; }
    public decimal Percent { get; set; }
    public decimal FixedFee { get; set; }
    public decimal CommissionAmount { get; set; }
    public string? Status { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class BillingFolioStorage
{
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? GroupKey { get; set; }
    public string? PayerId { get; set; }
    public string? PayerKind { get; set; }
    public string? Name { get; set; }
    public bool IsDefault { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class BillingChargeStorage
{
    public string? FolioId { get; set; }
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? GroupKey { get; set; }
    public string? JournalId { get; set; }
    public string? ChargeKind { get; set; }
    public string? Description { get; set; }
    public decimal Quantity { get; set; } = 1;
    public decimal UnitAmount { get; set; }
    public decimal Net { get; set; }
    public decimal Tax { get; set; }
    public decimal Gross { get; set; }
    public string? TaxCategory { get; set; }
    public decimal TaxRate { get; set; }
    public string? ExemptionReason { get; set; }
    public bool CityTax { get; set; }
    public decimal BaseNet { get; set; }
    public decimal BaseTax { get; set; }
    public decimal BaseGross { get; set; }
    public string? InvoicedDocumentId { get; set; }
    public string? SplitParentId { get; set; }
    public List<BillingChargeAllocationStorage> Allocations { get; set; } = [];
}

/// <summary>How much of one charge an issued invoice still holds, after credits.</summary>
public sealed class BillingChargeAllocationStorage
{
    public string? DocumentId { get; set; }
    public int Line { get; set; }
    public decimal InvoicedGross { get; set; }
    public decimal CreditedGross { get; set; }
    public bool Reopened { get; set; }
}

public sealed class BillingDebtorStorage
{
    public string? PayerId { get; set; }
    public string? Kind { get; set; }
    public string? Name { get; set; }
    public int PaymentTermsDays { get; set; } = 14;
    public string? Language { get; set; }
    public string? Currency { get; set; }
    public DateTime CreatedUtc { get; set; }
    public bool DunningPaused { get; set; }
    public string? DunningPauseReason { get; set; }
}

public sealed class BillingOpenItemStorage
{
    public string? InvoiceId { get; set; }
    public string? DebtorId { get; set; }
    public string? Number { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal OriginalAmount { get; set; }
    public decimal OpenAmount { get; set; }
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? PayerId { get; set; }
    public string? PayerName { get; set; }
    public string? PayerKind { get; set; }
    public string? Currency { get; set; }
    public string? Language { get; set; }
    public string? PropertyId { get; set; }
    public bool DunningPaused { get; set; }
    public string? DunningPauseReason { get; set; }
    public int DunningLevel { get; set; }
    public DateTime? LastDunnedUtc { get; set; }
    public List<BillingDunningHistoryStorage> DunningHistory { get; set; } = [];
    public List<BillingAllocationStorage> Allocations { get; set; } = [];
}

public sealed class BillingDunningHistoryStorage
{
    public int Level { get; set; }
    public string? LevelName { get; set; }
    public DateOnly Date { get; set; }
    public string? DunningDocumentId { get; set; }
    public string? ReferenceNumber { get; set; }
    public decimal FeeAmount { get; set; }
    public decimal InterestAmount { get; set; }
}

public sealed class BillingDunningDocumentStorage
{
    public string? ReferenceNumber { get; set; }
    public string? InvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? DebtorId { get; set; }
    public string? PayerId { get; set; }
    public string? PayerName { get; set; }
    public string? PayerKind { get; set; }
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? PropertyId { get; set; }
    public int Level { get; set; }
    public string? LevelName { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public int DaysOverdue { get; set; }
    public decimal OpenAmount { get; set; }
    public decimal FeeAmount { get; set; }
    public decimal InterestAmount { get; set; }
    public decimal TotalDue { get; set; }
    public string? Currency { get; set; }
    public string? Language { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? SentUtc { get; set; }
    public string? SentBy { get; set; }
    public string? SentChannel { get; set; }
    public string? SentNote { get; set; }
}

public sealed class BillingDunningRunStorage
{
    public DateTime RunUtc { get; set; }
    public DateOnly AsOf { get; set; }
    public string? TriggeredBy { get; set; }
    public string? PropertyId { get; set; }
    public int EvaluatedCount { get; set; }
    public int IssuedCount { get; set; }
    public int SkippedPausedCount { get; set; }
    public List<string> DocumentIds { get; set; } = [];
}

public sealed class BillingAllocationStorage
{
    public string? InvoiceId { get; set; }
    public string? PaymentId { get; set; }
    public string? CreditNoteId { get; set; }
    public decimal Amount { get; set; }
    public DateTime AllocatedUtc { get; set; }
}

public sealed class BillingDebtorPaymentStorage
{
    public string? DebtorId { get; set; }
    public decimal Amount { get; set; }
    public decimal Unallocated { get; set; }
    public string? Method { get; set; }
    public string? Reference { get; set; }
    public DateTime PostedUtc { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? CreatedBy { get; set; }
    public List<BillingAllocationStorage> Allocations { get; set; } = [];
}

public sealed class BillingSequenceStorage
{
    public string? PropertyId { get; set; }
    public string? DocumentType { get; set; }
    public int FiscalYear { get; set; }
    public int Last { get; set; }
    public string? Prefix { get; set; }
    public string? Format { get; set; }
}
