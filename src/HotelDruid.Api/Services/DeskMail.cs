using System.Text;

namespace HotelDruid.Api.Services;

/// <summary>
/// The readable invoice is the HTML body. A business invoice also carries the EN 16931 file.
/// </summary>
public static class DeskMail
{
    public static string Build(string htmlBody, DocumentContext ctx)
    {
        string? attachmentName = null;
        string? attachment = null;
        if (ctx.BusinessEInvoice
            && InvoiceSeries.IsInvoice(ctx.DocumentTemplateType)
            && !string.IsNullOrWhiteSpace(ctx.ClientVatNumber))
        {
            attachmentName = $"invoice-{(string.IsNullOrWhiteSpace(ctx.InvoiceNumber) ? ctx.BookingId : ctx.InvoiceNumber)}.xml";
            attachment = En16931Invoice.Write(ctx);
        }

        return Write(htmlBody, ctx, attachmentName, attachment);
    }

    public static string Write(string htmlBody, DocumentContext ctx, string? attachmentName, string? attachment)
    {
        var subject = $"Booking {ctx.BookingId} – {ctx.DocumentTemplateType.Replace('-', ' ')}";
        var toAddress = ctx.ClientEmail;
        var fromAddress = ctx.HotelEmail.Length > 0 ? ctx.HotelEmail : "noreply@hoteldruid.local";
        var boundary = $"=_{Guid.NewGuid():N}";
        var hasFile = !string.IsNullOrWhiteSpace(attachmentName) && !string.IsNullOrWhiteSpace(attachment);

        var sb = new StringBuilder();
        sb.AppendLine("MIME-Version: 1.0");
        sb.AppendLine($"Date: {DateTime.UtcNow:R}");
        sb.AppendLine($"From: {ctx.HotelName} <{fromAddress}>");
        if (!string.IsNullOrWhiteSpace(toAddress))
            sb.AppendLine($"To: {ctx.ClientFullName} <{toAddress}>");
        if (ctx.HotelEmail.Length > 0)
            sb.AppendLine($"Reply-To: {ctx.HotelName} <{fromAddress}>");
        sb.AppendLine($"Subject: {subject}");
        sb.AppendLine($"Content-Type: multipart/{(hasFile ? "mixed" : "alternative")}; boundary=\"{boundary}\"");
        sb.AppendLine();
        sb.AppendLine($"--{boundary}");
        sb.AppendLine("Content-Type: text/html; charset=utf-8");
        sb.AppendLine("Content-Transfer-Encoding: base64");
        sb.AppendLine();
        sb.AppendLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(htmlBody)));
        if (hasFile)
        {
            sb.AppendLine($"--{boundary}");
            sb.AppendLine($"Content-Type: application/xml; name=\"{attachmentName}\"");
            sb.AppendLine("Content-Transfer-Encoding: base64");
            sb.AppendLine($"Content-Disposition: attachment; filename=\"{attachmentName}\"");
            sb.AppendLine();
            sb.AppendLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(attachment!)));
        }
        sb.AppendLine($"--{boundary}--");
        return sb.ToString();
    }
}
