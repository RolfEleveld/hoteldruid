using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public static class BillingValidator
{
    public static string? Payer(BillingPayerWriteDto? request)
    {
        if (request is null)
            return "A payer is required.";
        if (!BillingPartyKind.IsKnown(request.Kind))
            return "Payer kind must be Guest, Company, TravelAgency, or Channel.";
        if (string.IsNullOrWhiteSpace(request.Name) && string.IsNullOrWhiteSpace(request.ClientId))
            return "A payer needs a name or a client.";
        return null;
    }

    public static string? Draft(BillingDraftRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.BookingId) || request.Year <= 0)
            return "A booking year and id are required.";
        var type = string.IsNullOrWhiteSpace(request.Type) ? BillingDocumentType.Invoice : request.Type.Trim();
        if (!BillingDocumentType.IsKnown(type))
            return "Document type must be Invoice, CreditNote, PrepaymentInvoice, or FinalInvoice.";
        if (!string.IsNullOrWhiteSpace(request.RelatedDocumentId) && string.IsNullOrWhiteSpace(request.RelationType))
            return "A related document needs a relation type.";
        return null;
    }

    public static string? Issue(string? type, string? state)
    {
        if (!string.Equals(state, BillingDocumentState.Draft, StringComparison.OrdinalIgnoreCase)
            && !BillingDocumentState.IsIssuedFamily(state))
            return "Only a draft can be issued.";
        if (!string.Equals(type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase))
            return "This step issues Invoice and CreditNote documents. Prepayment invoices and final invoices are reserved for later steps.";
        return null;
    }

    public static string? Edit(string? state)
        => BillingDocumentState.IsIssuedFamily(state)
            ? "An issued document is immutable. Correct it with a linked document."
            : null;
}
