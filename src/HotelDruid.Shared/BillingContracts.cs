namespace HotelDruid.Shared;

/// <summary>Who pays. Guest is the default folio party. Company, agency, and channel reuse client rows when they exist.</summary>
public static class BillingPartyKind
{
    public const string Guest = "Guest";
    public const string Company = "Company";
    public const string TravelAgency = "TravelAgency";
    public const string Channel = "Channel";

    public static readonly IReadOnlyList<string> All = [Guest, Company, TravelAgency, Channel];

    public static bool IsKnown(string? kind)
        => All.Any(item => string.Equals(item, kind, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Fiscal document kinds. This step issues Invoice. The others are reserved for later steps.</summary>
public static class BillingDocumentType
{
    public const string Invoice = "Invoice";
    public const string CreditNote = "CreditNote";
    public const string PrepaymentInvoice = "PrepaymentInvoice";
    public const string FinalInvoice = "FinalInvoice";

    public static readonly IReadOnlyList<string> All = [Invoice, CreditNote, PrepaymentInvoice, FinalInvoice];

    public static bool IsKnown(string? type)
        => All.Any(item => string.Equals(item, type, StringComparison.OrdinalIgnoreCase));
}

public static class BillingDocumentState
{
    public const string Draft = "Draft";
    public const string Issued = "Issued";
    public const string Credited = "Credited";
    public const string PartiallyCredited = "PartiallyCredited";

    public static bool IsIssuedFamily(string? state)
        => state is Issued or Credited or PartiallyCredited;
}

/// <summary>How a later document points at an earlier one. Corrections never edit an issued snapshot.</summary>
public static class BillingRelationType
{
    public const string CreditOf = "CreditOf";
    public const string Cancels = "Cancels";
    public const string Settles = "Settles";
    public const string Replaces = "Replaces";
}

public static class BillingTaxCategory
{
    public const string Standard = "S";
    public const string Zero = "Z";
    public const string Exempt = "E";
    public const string ReverseCharge = "AE";
    public const string OutsideScope = "O";
    public const string CityTax = "CityTax";
}

/// <summary>Roles a booking party can hold. The list is open: a later role is stored as its own name.</summary>
public static class BookingPartyRole
{
    public const string Guest = "Guest";
    public const string Booker = "Booker";
    public const string Payer = "Payer";
    public const string InvoiceRecipient = "InvoiceRecipient";

    public static readonly IReadOnlyList<string> Known = [Guest, Booker, Payer, InvoiceRecipient];
}

/// <summary>One role on a booking, pointing at a client or a billing payer. The same record may hold several roles as separate entries.</summary>
public record BookingPartyDto(
    string? Role = null,
    string? ClientId = null,
    string? PayerId = null);

public record BookingPartiesDto(
    List<BookingPartyDto>? Parties = null,
    bool Derived = false);

public record BillingPayerDto(
    string? Id = null,
    string? Kind = null,
    string? ClientId = null,
    string? ChannelCode = null,
    string? Name = null,
    string? Street = null,
    string? StreetNumber = null,
    string? PostalCode = null,
    string? City = null,
    string? Region = null,
    string? Country = null,
    string? VatNumber = null,
    string? TaxId = null,
    string? CodiceFiscale = null,
    string? SdiCode = null,
    string? Pec = null,
    string? Nif = null,
    string? Language = null,
    string? Currency = null);

public record BillingLineDto(
    string? Description = null,
    decimal Quantity = 1,
    decimal UnitAmount = 0,
    decimal Net = 0,
    decimal Tax = 0,
    decimal Gross = 0,
    string? TaxCategory = null,
    decimal TaxRate = 0,
    string? ExemptionReason = null,
    bool CityTax = false,
    decimal BaseNet = 0,
    decimal BaseTax = 0,
    decimal BaseGross = 0,
    string? ChargeKind = null,
    string? ChargeId = null);

public record BillingTaxBreakdownDto(
    string? TaxCategory = null,
    decimal TaxRate = 0,
    decimal Net = 0,
    decimal Tax = 0,
    decimal Gross = 0,
    string? ExemptionReason = null,
    bool CityTax = false,
    decimal BaseNet = 0,
    decimal BaseTax = 0,
    decimal BaseGross = 0);

public record BillingPartySnapshotDto(
    string? Name = null,
    string? Street = null,
    string? StreetNumber = null,
    string? PostalCode = null,
    string? City = null,
    string? Region = null,
    string? Country = null,
    string? VatNumber = null,
    string? TaxId = null,
    string? CodiceFiscale = null,
    string? SdiCode = null,
    string? Pec = null,
    string? Nif = null,
    string? Language = null,
    string? Email = null,
    string? Kind = null);

public record BillingDocumentDto(
    string? Id = null,
    string? Type = null,
    string? State = null,
    string? BookingId = null,
    int Year = 0,
    string? FolioId = null,
    string? PropertyId = null,
    int FiscalYear = 0,
    string? PayerId = null,
    string? Number = null,
    string? RelatedDocumentId = null,
    string? RelationType = null,
    string? Currency = null,
    string? BaseCurrency = null,
    decimal ExchangeRate = 1,
    int CurrencyDecimals = 2,
    decimal NetTotal = 0,
    decimal TaxTotal = 0,
    decimal CityTaxTotal = 0,
    decimal GrossTotal = 0,
    decimal BaseNetTotal = 0,
    decimal BaseTaxTotal = 0,
    decimal BaseGrossTotal = 0,
    DateTime? CreatedUtc = null,
    DateTime? IssuedUtc = null,
    string? IssuedBy = null,
    string? IdempotencyKey = null,
    BillingPartySnapshotDto? Payer = null,
    BillingPartySnapshotDto? Seller = null,
    List<BillingLineDto>? Lines = null,
    List<BillingTaxBreakdownDto>? TaxBreakdown = null,
    decimal PrepaidAmount = 0,
    DateOnly? ArrivalDate = null,
    DateOnly? DepartureDate = null,
    BillingPartySnapshotDto? InvoiceRecipient = null,
    string? GroupKey = null,
    List<string>? BookingIds = null,
    string? RelatedNumber = null,
    decimal CommissionAmount = 0,
    string? CommissionChannel = null,
    DateOnly? DueDate = null,
    int PaymentTermsDays = 0,
    string? DebtorId = null,
    decimal PaidAmount = 0,
    decimal DeductedAmount = 0,
    List<BillingPrepaymentDeductionDto>? PrepaymentDeductions = null);

public record BillingIssueRequest(string? IdempotencyKey = null, string? CreatedBy = null);

public record BillingDraftRequest(
    string? BookingId = null,
    int Year = 0,
    string? PayerId = null,
    string? Type = null,
    string? RelatedDocumentId = null,
    string? RelationType = null,
    string? Currency = null,
    decimal? ExchangeRate = null,
    string? FolioId = null);

public record BillingPayerWriteDto(
    string? Kind = null,
    string? ClientId = null,
    string? ChannelCode = null,
    string? Name = null,
    string? Street = null,
    string? StreetNumber = null,
    string? PostalCode = null,
    string? City = null,
    string? Region = null,
    string? Country = null,
    string? VatNumber = null,
    string? TaxId = null,
    string? CodiceFiscale = null,
    string? SdiCode = null,
    string? Pec = null,
    string? Nif = null,
    string? Language = null,
    string? Currency = null);

public record BookingBillingLinkDto(string? DefaultPayerId = null, List<string>? PayerIds = null);

public record BillingPrepaymentRequest(
    string? BookingId = null,
    int Year = 0,
    string? GroupKey = null,
    string? FolioId = null,
    string? PayerId = null,
    decimal? Amount = null,
    decimal? Percent = null,
    string? Description = null,
    decimal? TaxRate = null,
    bool? VatOnPrepayments = null,
    string? Currency = null,
    decimal? ExchangeRate = null);

public record BillingPrepaymentPaymentRequest(
    decimal Amount = 0,
    string? Method = null,
    string? Reference = null,
    string? IdempotencyKey = null,
    string? CreatedBy = null);

public record BillingPrepaymentPaymentDto(
    string? Id = null,
    string? DocumentId = null,
    string? BookingId = null,
    decimal Amount = 0,
    string? Method = null,
    string? Reference = null,
    DateTime? PostedUtc = null,
    string? IdempotencyKey = null);

public record BillingPrepaymentDeductionDto(
    string? PrepaymentDocumentId = null,
    string? PrepaymentNumber = null,
    decimal Net = 0,
    decimal Tax = 0,
    decimal Gross = 0,
    decimal TaxRate = 0,
    string? TaxCategory = null);
