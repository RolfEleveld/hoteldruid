using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

/// <summary>
/// Contract between the core API and optional country packs that render billing documents in a
/// country-specific format (for example the German ZUGFeRD PDF/A-3b). A pack contributes renderers by
/// implementing <see cref="IComplianceDocumentRendererContributor"/> on its pack instance; the core
/// resolves them only through <c>CountryComplianceLoader</c> and only while that pack is enabled.
/// </summary>
public interface IComplianceDocumentRendererContributor
{
    IReadOnlyList<IComplianceDocumentRenderer> GetDocumentRenderers();
}

public interface IComplianceDocumentRenderer
{
    /// <summary>The render format this renderer produces, e.g. "zugferd".</summary>
    string Format { get; }
    string ContentType { get; }
    string FileNameSuffix { get; }
    byte[] Render(ComplianceDocumentRenderRequest request);
}

/// <summary>Input for a pack document renderer: the already generated invoice XML plus the visible invoice data.</summary>
public sealed record ComplianceDocumentRenderRequest(
    ComplianceInvoiceView Invoice,
    string InvoiceXml,
    ComplianceInvoiceRenderOptions? Options = null);

public sealed record ComplianceInvoiceRenderOptions(
    bool XRechnungProfile = false,
    string? BuyerReference = null,
    string? SellerTaxNumber = null,
    string? SellerIban = null,
    string? PaymentTermsDescription = null,
    DateOnly? DueDate = null);

public sealed record ComplianceInvoicePartyView(
    string? Name,
    string? Street,
    string? StreetNumber,
    string? PostalCode,
    string? City,
    string? Country,
    string? VatNumber);

public sealed record ComplianceInvoiceLine(
    string? Description,
    decimal Net,
    decimal Tax,
    decimal Gross,
    decimal TaxRate);

public sealed record ComplianceInvoiceView(
    string? DocumentId,
    string? Number,
    string? Type,
    string? Currency,
    DateTime IssuedUtc,
    ComplianceInvoicePartyView? Seller,
    ComplianceInvoicePartyView? Payer,
    IReadOnlyList<ComplianceInvoiceLine> Lines,
    decimal NetTotal,
    decimal TaxTotal,
    decimal CityTaxTotal,
    decimal GrossTotal,
    decimal PrepaidAmount);
