namespace HotelDruid.Api.Services;

/// <summary>
/// Complete data context assembled for a given booking before template rendering.
/// All lists are included so templates can iterate them with FOREACH markers.
/// </summary>
public sealed class DocumentContext
{
    // --- Hotel (from SystemConfiguration.Settings) ---
    public string HotelName { get; init; } = string.Empty;
    public string HotelAddress { get; init; } = string.Empty;
    public string HotelCity { get; init; } = string.Empty;
    public string HotelPhone { get; init; } = string.Empty;
    public string HotelEmail { get; init; } = string.Empty;
    public string HotelVatNumber { get; init; } = string.Empty;
    public string HotelCurrency { get; init; } = string.Empty;

    // --- Booking ---
    public string BookingId { get; init; } = string.Empty;
    public int BookingYear { get; init; }
    public string BookingArrivalDate { get; init; } = string.Empty;
    public string BookingDepartureDate { get; init; } = string.Empty;
    public int BookingNights { get; init; }
    public string BookingStatus { get; init; } = string.Empty;
    public string BookingNotes { get; init; } = string.Empty;
    /// <summary>Human reference: arrival date and room. Rooms are unique, so this identifies the stay.</summary>
    public string BookingReference { get; init; } = string.Empty;
    /// <summary>Data URL of a QR code that opens this stay in the installed desk or at the hotel's address.</summary>
    public string BookingQrCode { get; init; } = string.Empty;
    /// <summary>Base58 confirmation code printed as XXX-XXX.</summary>
    public string BookingConfirmationCode { get; init; } = string.Empty;
    /// <summary>Data URL of a QR code that holds the confirmation code for the guest.</summary>
    public string BookingConfirmationQrCode { get; init; } = string.Empty;
    public string InvoiceNumber { get; init; } = string.Empty;
    public string ReceiptNumber { get; init; } = string.Empty;
    public string InvoiceQrCode { get; init; } = string.Empty;
    public string PaymentQrCode { get; init; } = string.Empty;

    // --- Primary client (booking holder) ---
    public string ClientLastName { get; init; } = string.Empty;
    public string ClientFirstName { get; init; } = string.Empty;
    public string ClientFullName { get; init; } = string.Empty;
    public string ClientTitle { get; init; } = string.Empty;
    public string ClientEmail { get; init; } = string.Empty;
    public string ClientPhone { get; init; } = string.Empty;
    public string ClientStreet { get; init; } = string.Empty;
    public string ClientStreetNumber { get; init; } = string.Empty;
    public string ClientCity { get; init; } = string.Empty;
    public string ClientPostalCode { get; init; } = string.Empty;
    public string ClientRegion { get; init; } = string.Empty;
    public string ClientNation { get; init; } = string.Empty;
    public string ClientTaxCode { get; init; } = string.Empty;
    public string ClientVatNumber { get; init; } = string.Empty;
    public string ClientGender { get; init; } = string.Empty;
    public string ClientDateOfBirth { get; init; } = string.Empty;
    public string ClientNationality { get; init; } = string.Empty;
    public string ClientDocumentNumber { get; init; } = string.Empty;

    // --- Room ---
    public string RoomName { get; init; } = string.Empty;
    public string RoomFloor { get; init; } = string.Empty;
    public string RoomHouseNumber { get; init; } = string.Empty;
    public int RoomCapacity { get; init; }

    // --- Financial summary ---
    public string InvoiceTotalAmount { get; init; } = string.Empty;
    public string InvoiceCurrency { get; init; } = string.Empty;
    public string InvoicePrepaidAmount { get; init; } = string.Empty;
    public string InvoicePaymentsTotal { get; init; } = string.Empty;
    public string InvoiceRefundsTotal { get; init; } = string.Empty;
    public string InvoiceDepositsHeld { get; init; } = string.Empty;
    public string InvoiceTotalDue { get; init; } = string.Empty;
    public string DeliverToHtml { get; init; } = string.Empty;
    public string InvoiceDocumentType { get; init; } = string.Empty;
    public string InvoiceState { get; init; } = string.Empty;
    public string InvoiceIssueDate { get; init; } = string.Empty;
    public string InvoiceDueDate { get; init; } = string.Empty;
    public string StatementDate { get; init; } = string.Empty;
    public string DebtorName { get; init; } = string.Empty;
    public string DebtorBalance { get; init; } = string.Empty;
    public string AgingCurrent { get; init; } = string.Empty;
    public string Aging30 { get; init; } = string.Empty;
    public string Aging60 { get; init; } = string.Empty;
    public string Aging90 { get; init; } = string.Empty;
    public string InvoicePeriodStart { get; init; } = string.Empty;
    public string InvoicePeriodEnd { get; init; } = string.Empty;
    public string InvoiceServicePeriod { get; init; } = string.Empty;
    public string InvoiceRelatedNumber { get; init; } = string.Empty;
    public string PayerKind { get; init; } = string.Empty;
    public string PayerName { get; init; } = string.Empty;
    public string PayerStreet { get; init; } = string.Empty;
    public string PayerStreetNumber { get; init; } = string.Empty;
    public string PayerPostalCode { get; init; } = string.Empty;
    public string PayerCity { get; init; } = string.Empty;
    public string PayerRegion { get; init; } = string.Empty;
    public string PayerCountry { get; init; } = string.Empty;
    public string PayerVatNumber { get; init; } = string.Empty;
    public string PayerTaxCode { get; init; } = string.Empty;
    public string PayerCodiceFiscale { get; init; } = string.Empty;
    public string PayerSdiCode { get; init; } = string.Empty;
    public string PayerPec { get; init; } = string.Empty;
    public string PayerNif { get; init; } = string.Empty;
    public string BookerName { get; init; } = string.Empty;
    public string TaxNotice { get; init; } = string.Empty;
    public string TaxNoticeDe { get; init; } = string.Empty;

    // --- Document meta ---
    public string DocumentToday { get; init; } = string.Empty;
    public string DocumentTemplateType { get; init; } = string.Empty;
    public string DocumentFileUntilNote { get; init; } = string.Empty;
    public bool BusinessEInvoice { get; init; }

    // --- Lists (expanded by FOREACH markers) ---
    public IReadOnlyList<GuestContextRow> Guests { get; init; } = [];
    public IReadOnlyList<CostContextRow> Costs { get; init; } = [];
    public IReadOnlyList<PaymentContextRow> Payments { get; init; } = [];
    public IReadOnlyList<TaxContextRow> Taxes { get; init; } = [];
    public IReadOnlyList<TaxLineContextRow> TaxLines { get; init; } = [];
}

public sealed class GuestContextRow
{
    public int GuestNumber { get; init; }
    public string FullName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string FirstName { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Phone { get; init; } = string.Empty;
    public string Nationality { get; init; } = string.Empty;
    public string DateOfBirth { get; init; } = string.Empty;
}

public sealed class CostContextRow
{
    public string Description { get; init; } = string.Empty;
    public string Amount { get; init; } = string.Empty;
    public string TariffId { get; init; } = string.Empty;
}

public sealed class TaxContextRow
{
    public string Label { get; init; } = string.Empty;
    public string Rate { get; init; } = string.Empty;
    public string Net { get; init; } = string.Empty;
    public string Tax { get; init; } = string.Empty;
    public string Gross { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string ExemptionReason { get; init; } = string.Empty;
}

public sealed class TaxLineContextRow
{
    public string Label { get; init; } = string.Empty;
    public string Amount { get; init; } = string.Empty;
}

public sealed class PaymentContextRow
{
    public string Amount { get; init; } = string.Empty;
    public string Date { get; init; } = string.Empty;
    public string Method { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
}
