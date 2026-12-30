using System.Globalization;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Paints an issued or draft billing document onto the existing invoice context so templates stay shared.</summary>
public static class BillingRender
{
    public static DocumentContext Overlay(DocumentContext context, BillingDocumentDto document)
    {
        var payer = document.Payer;
        return new DocumentContext
        {
            HotelName = document.Seller?.Name ?? context.HotelName,
            HotelAddress = document.Seller?.Street ?? context.HotelAddress,
            HotelCity = document.Seller?.City ?? context.HotelCity,
            HotelPhone = context.HotelPhone,
            HotelEmail = document.Seller?.Email ?? context.HotelEmail,
            HotelVatNumber = document.Seller?.VatNumber ?? context.HotelVatNumber,
            HotelCurrency = document.Currency ?? context.HotelCurrency,
            BookingId = context.BookingId,
            BookingYear = context.BookingYear,
            BookingArrivalDate = document.ArrivalDate?.ToString("yyyy-MM-dd") ?? context.BookingArrivalDate,
            BookingDepartureDate = document.DepartureDate?.ToString("yyyy-MM-dd") ?? context.BookingDepartureDate,
            BookingNights = context.BookingNights,
            BookingStatus = context.BookingStatus,
            BookingNotes = context.BookingNotes,
            BookingReference = context.BookingReference,
            BookingQrCode = context.BookingQrCode,
            BookingConfirmationCode = context.BookingConfirmationCode,
            BookingConfirmationQrCode = context.BookingConfirmationQrCode,
            InvoiceNumber = document.Number ?? context.InvoiceNumber,
            ReceiptNumber = context.ReceiptNumber,
            InvoiceQrCode = context.InvoiceQrCode,
            PaymentQrCode = context.PaymentQrCode,
            ClientLastName = payer?.Name ?? context.ClientLastName,
            ClientFirstName = string.Empty,
            ClientFullName = payer?.Name ?? context.ClientFullName,
            ClientTitle = context.ClientTitle,
            ClientEmail = payer?.Email ?? context.ClientEmail,
            ClientPhone = context.ClientPhone,
            ClientStreet = payer?.Street ?? context.ClientStreet,
            ClientStreetNumber = payer?.StreetNumber ?? context.ClientStreetNumber,
            ClientCity = payer?.City ?? context.ClientCity,
            ClientPostalCode = payer?.PostalCode ?? context.ClientPostalCode,
            ClientRegion = payer?.Region ?? context.ClientRegion,
            ClientNation = payer?.Country ?? context.ClientNation,
            ClientTaxCode = payer?.CodiceFiscale ?? payer?.Nif ?? payer?.TaxId ?? context.ClientTaxCode,
            ClientVatNumber = payer?.VatNumber ?? context.ClientVatNumber,
            ClientGender = context.ClientGender,
            ClientDateOfBirth = context.ClientDateOfBirth,
            ClientNationality = context.ClientNationality,
            ClientDocumentNumber = context.ClientDocumentNumber,
            RoomName = context.RoomName,
            RoomFloor = context.RoomFloor,
            RoomHouseNumber = context.RoomHouseNumber,
            RoomCapacity = context.RoomCapacity,
            InvoiceTotalAmount = Money(document.GrossTotal, document.Currency),
            InvoiceCurrency = document.Currency ?? context.InvoiceCurrency,
            InvoicePrepaidAmount = Money(document.PrepaidAmount, document.Currency),
            InvoicePaymentsTotal = context.InvoicePaymentsTotal,
            InvoiceRefundsTotal = context.InvoiceRefundsTotal,
            InvoiceDepositsHeld = context.InvoiceDepositsHeld,
            InvoiceTotalDue = Money(document.GrossTotal - document.PrepaidAmount, document.Currency),
            DeliverToHtml = DeliverTo(document.InvoiceRecipient),
            TaxNotice = context.TaxNotice,
            TaxNoticeDe = context.TaxNoticeDe,
            DocumentToday = document.IssuedUtc?.ToString("yyyy-MM-dd") ?? context.DocumentToday,
            DocumentTemplateType = context.DocumentTemplateType,
            DocumentFileUntilNote = context.DocumentFileUntilNote,
            BusinessEInvoice = true,
            Guests = context.Guests,
            Costs = (document.Lines ?? []).Select(line => new CostContextRow
            {
                Description = line.Description ?? "",
                Amount = Money(line.Net, document.Currency)
            }).ToList(),
            Payments = context.Payments,
            Taxes = (document.TaxBreakdown ?? []).Select(row => new TaxContextRow
            {
                Label = row.CityTax ? "City tax" : "VAT",
                Rate = row.TaxRate.ToString("0.##", CultureInfo.InvariantCulture),
                Net = Money(row.Net, document.Currency),
                Tax = Money(row.Tax, document.Currency),
                Gross = Money(row.Gross, document.Currency)
            }).ToList(),
            TaxLines = context.TaxLines
        };
    }

    private static string DeliverTo(BillingPartySnapshotDto? recipient)
    {
        if (recipient is null || string.IsNullOrWhiteSpace(recipient.Name))
            return string.Empty;
        var street = string.Join(" ", new[] { recipient.Street, recipient.StreetNumber }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var label = (recipient.Language ?? "en").Trim().ToLowerInvariant() switch
        {
            "it" => "Consegnare a",
            "es" => "Entregar a",
            "de" => "Zustellen an",
            _ => "Deliver to"
        };
        return "<div class=\"deliver-to\"><strong>" + label + "</strong><br>"
            + System.Net.WebUtility.HtmlEncode(recipient.Name) + "<br>"
            + System.Net.WebUtility.HtmlEncode(street) + "<br>"
            + System.Net.WebUtility.HtmlEncode(string.Join(" ", new[] { recipient.PostalCode, recipient.City }.Where(part => !string.IsNullOrWhiteSpace(part))))
            + "</div>";
    }

    private static string Money(decimal value, string? currency)
        => BillingMoney.Format(value, currency);
}
