using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// German pack contribution: renders ZUGFeRD 2.3 / Factur-X PDF/A-3b invoices. miPDFlib and the bundled
/// DejaVu Sans font live only in this pack and are loaded only when the German pack is enabled.
/// </summary>
public sealed class GermanyZugferdDocumentRenderer : IComplianceDocumentRenderer
{
    public const string ZugferdFormat = "zugferd";

    public string Format => ZugferdFormat;
    public string ContentType => "application/pdf";
    public string FileNameSuffix => "-zugferd.pdf";

    public byte[] Render(ComplianceDocumentRenderRequest request)
        => ZugferdPdfBuilder.BuildFromXml(request.Invoice, request.InvoiceXml, request.Options);
}
