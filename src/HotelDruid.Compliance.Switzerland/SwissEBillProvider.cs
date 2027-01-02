namespace HotelDruid.Compliance.Switzerland;

/// <summary>
/// Pluggable provider interface for SIX eBill (Switzerland).
/// Assessment: SIX eBill is a closed, regulated Swiss banking network operated by SIX BBS AG.
/// A hotel cannot submit eBill invoices directly over a public API; live participation requires
/// contracting with an accredited SIX eBill Network Partner (or a Swiss bank eBill portal) and
/// onboarding with a SIX Biller ID (eBillAccountID).
/// Official reference: https://www.ebill.ch/en/for-companies.html
/// </summary>
public interface ISwissEBillProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsSimulated { get; }
    SwissEBillSubmissionResult SubmitInvoice(SwissEBillInvoiceRequest request);
}

public sealed record SwissEBillInvoiceRequest(
    string BillerId,
    string InvoiceNumber,
    DateOnly IssueDate,
    DateOnly DueDate,
    string Currency,
    decimal GrossAmount,
    string RecipientEmailOrEBillId,
    string? PdfAttachmentFileName = null);

public sealed record SwissEBillSubmissionResult(
    string ProviderId,
    string SubmissionId,
    bool IsSimulated,
    string Status,
    string Note);

/// <summary>
/// Dry-run interface stub for SIX eBill. Does not invent a SIX wire protocol; clearly reports
/// the SIX Network Partner onboarding prerequisite.
/// </summary>
public sealed class DryRunSwissEBillStubProvider : ISwissEBillProvider
{
    public const string OfficialInfoUrl = "https://www.ebill.ch/en/for-companies.html";
    public string ProviderId => "stub-dry-run";
    public string DisplayName => "SIX eBill Interface Stub (dry-run; requires SIX Network Partner)";
    public bool IsSimulated => true;

    public SwissEBillSubmissionResult SubmitInvoice(SwissEBillInvoiceRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.BillerId))
            throw new ArgumentException("SIX eBill requires a registered BillerId (eBillAccountID) from a SIX Network Partner.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.InvoiceNumber))
            throw new ArgumentException("InvoiceNumber is required.", nameof(request));

        return new SwissEBillSubmissionResult(
            ProviderId: ProviderId,
            SubmissionId: $"STUB-EBILL-{request.IssueDate:yyyyMMdd}-{request.InvoiceNumber}",
            IsSimulated: true,
            Status: "stub-not-transmitted",
            Note: "SIX eBill requires contracting an accredited eBill Network Partner. Use SIX QR-bill v2.3 for direct invoice delivery without a network partner.");
    }
}
