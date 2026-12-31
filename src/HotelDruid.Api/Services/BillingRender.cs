using System.Globalization;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Paints an issued or draft billing document onto the existing invoice context so templates stay shared.</summary>
public static class BillingRender
{
    public static DocumentContext Overlay(DocumentContext context, BillingDocumentDto document, string? bookerName = null, string? relatedNumber = null)
    {
        var payer = document.Payer;
        var language = LanguageOf(context.DocumentTemplateType, payer?.Language);
        var periodStart = document.ArrivalDate?.ToString("yyyy-MM-dd") ?? context.BookingArrivalDate;
        var periodEnd = document.DepartureDate?.ToString("yyyy-MM-dd") ?? context.BookingDepartureDate;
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
            DeliverToHtml = DeliverTo(document.InvoiceRecipient, language),
            InvoiceDocumentType = DocumentTitle(document.Type, language),
            InvoiceState = StateTitle(document.State, language),
            InvoiceIssueDate = document.IssuedUtc?.ToString("yyyy-MM-dd") ?? "",
            InvoiceDueDate = document.DueDate?.ToString("yyyy-MM-dd") ?? "",
            InvoicePeriodStart = periodStart,
            InvoicePeriodEnd = periodEnd,
            InvoiceServicePeriod = string.IsNullOrWhiteSpace(periodStart) && string.IsNullOrWhiteSpace(periodEnd) ? "" : periodStart + " – " + periodEnd,
            InvoiceRelatedNumber = relatedNumber ?? "",
            PayerKind = KindTitle(payer?.Kind, language),
            PayerName = payer?.Name ?? "",
            PayerStreet = payer?.Street ?? "",
            PayerStreetNumber = payer?.StreetNumber ?? "",
            PayerPostalCode = payer?.PostalCode ?? "",
            PayerCity = payer?.City ?? "",
            PayerRegion = payer?.Region ?? "",
            PayerCountry = payer?.Country ?? "",
            PayerVatNumber = payer?.VatNumber ?? "",
            PayerTaxCode = payer?.TaxId ?? payer?.CodiceFiscale ?? payer?.Nif ?? "",
            PayerCodiceFiscale = payer?.CodiceFiscale ?? "",
            PayerSdiCode = payer?.SdiCode ?? "",
            PayerPec = payer?.Pec ?? "",
            PayerNif = payer?.Nif ?? "",
            BookerName = bookerName ?? "",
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
                Label = TaxLabel(row.CityTax, language),
                Category = row.CityTax ? "E" : row.TaxCategory ?? "",
                ExemptionReason = LocalizeReason(row.ExemptionReason, row.CityTax, language),
                Rate = row.TaxRate.ToString("0.##", CultureInfo.InvariantCulture),
                Net = Money(row.Net, document.Currency),
                Tax = Money(row.Tax, document.Currency),
                Gross = Money(row.Gross, document.Currency)
            }).ToList(),
            TaxLines = context.TaxLines
        };
    }

    private static string LanguageOf(string? templateType, string? payerLanguage)
    {
        return templateType switch
        {
            "fattura" or "ricevuta" => "it",
            "factura" or "recibo" => "es",
            "rechnung" or "quittung" => "de",
            "invoice" or "receipt" => "en",
            _ => BillingService.NormalizeLanguage(payerLanguage)
        };
    }

    private static string TaxLabel(bool cityTax, string language) => (language, cityTax) switch
    {
        ("it", true) => "Imposta di soggiorno",
        ("it", false) => "IVA",
        ("es", true) => "Tasa turística",
        ("es", false) => "IVA",
        ("de", true) => "Kurtaxe",
        ("de", false) => "MwSt",
        (_, true) => "City tax",
        _ => "VAT"
    };

    private static string LocalizeReason(string? reason, bool cityTax, string language)
    {
        if (!cityTax)
            return reason ?? "";
        return language switch
        {
            "it" => "L'imposta di soggiorno è un tributo comunale riscosso per l'ente locale e non è soggetta a IVA.",
            "es" => "La tasa turística es un tributo municipal cobrado para la autoridad local y no está sujeta a IVA.",
            "de" => "Die Kurtaxe ist eine kommunale Abgabe für die örtliche Behörde und unterliegt nicht der MwSt.",
            _ => reason ?? BillingTax.CityTaxExemptionReason
        };
    }

    private static string DocumentTitle(string? type, string language) => (language, type) switch
    {
        ("it", BillingDocumentType.CreditNote) => "Nota di credito",
        ("it", BillingDocumentType.PrepaymentInvoice) => "Fattura di acconto",
        ("it", BillingDocumentType.FinalInvoice) => "Fattura finale",
        ("it", _) => "Fattura",
        ("es", BillingDocumentType.CreditNote) => "Nota de crédito",
        ("es", BillingDocumentType.PrepaymentInvoice) => "Factura de anticipo",
        ("es", BillingDocumentType.FinalInvoice) => "Factura final",
        ("es", _) => "Factura",
        ("de", BillingDocumentType.CreditNote) => "Gutschrift",
        ("de", BillingDocumentType.PrepaymentInvoice) => "Anzahlungsrechnung",
        ("de", BillingDocumentType.FinalInvoice) => "Schlussrechnung",
        ("de", _) => "Rechnung",
        (_, BillingDocumentType.CreditNote) => "Credit note",
        (_, BillingDocumentType.PrepaymentInvoice) => "Prepayment invoice",
        (_, BillingDocumentType.FinalInvoice) => "Final invoice",
        _ => "Invoice"
    };

    private static string StateTitle(string? state, string language) => (language, state) switch
    {
        ("it", BillingDocumentState.Issued) => "Emessa",
        ("it", BillingDocumentState.Draft) => "Bozza",
        ("es", BillingDocumentState.Issued) => "Emitida",
        ("es", BillingDocumentState.Draft) => "Borrador",
        ("de", BillingDocumentState.Issued) => "Ausgestellt",
        ("de", BillingDocumentState.Draft) => "Entwurf",
        (_, BillingDocumentState.Issued) => "Issued",
        (_, BillingDocumentState.Draft) => "Draft",
        _ => state ?? ""
    };

    private static string KindTitle(string? kind, string language) => (language, kind) switch
    {
        ("it", BillingPartyKind.Company) => "Azienda",
        ("it", BillingPartyKind.TravelAgency) => "Agenzia",
        ("it", BillingPartyKind.Channel) => "Canale",
        ("it", _) => "Ospite",
        ("es", BillingPartyKind.Company) => "Empresa",
        ("es", BillingPartyKind.TravelAgency) => "Agencia",
        ("es", BillingPartyKind.Channel) => "Canal",
        ("es", _) => "Huésped",
        ("de", BillingPartyKind.Company) => "Firma",
        ("de", BillingPartyKind.TravelAgency) => "Agentur",
        ("de", BillingPartyKind.Channel) => "Kanal",
        ("de", _) => "Gast",
        (_, BillingPartyKind.Company) => "Company",
        (_, BillingPartyKind.TravelAgency) => "Travel agency",
        (_, BillingPartyKind.Channel) => "Channel",
        _ => "Guest"
    };

    private static string DeliverTo(BillingPartySnapshotDto? recipient, string language)
    {
        if (recipient is null || string.IsNullOrWhiteSpace(recipient.Name))
            return string.Empty;
        var street = string.Join(" ", new[] { recipient.Street, recipient.StreetNumber }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var label = language switch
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

    public static DocumentContext Statement(
        BillingDebtorDto debtor,
        IReadOnlyList<BillingOpenItemDto> items,
        string templateType,
        DateOnly asOf)
    {
        var open = items.Where(item => item.OpenAmount > 0).ToList();
        return new DocumentContext
        {
            DocumentTemplateType = templateType,
            InvoiceCurrency = debtor.Currency ?? "EUR",
            StatementDate = asOf.ToString("yyyy-MM-dd"),
            DebtorName = debtor.Name ?? "",
            DebtorBalance = Money(debtor.Balance, debtor.Currency),
            AgingCurrent = Money(debtor.Current, debtor.Currency),
            Aging30 = Money(debtor.Days30, debtor.Currency),
            Aging60 = Money(debtor.Days60, debtor.Currency),
            Aging90 = Money(debtor.Days90, debtor.Currency),
            PayerName = debtor.Name ?? "",
            Costs = open.Select(item => new CostContextRow
            {
                Description = (item.Number ?? item.InvoiceId ?? "") + " · " + (item.DueDate?.ToString("yyyy-MM-dd") ?? ""),
                Amount = Money(item.OpenAmount, debtor.Currency)
            }).ToList()
        };
    }

    public static DocumentContext Dunning(BillingDunningDocumentDto doc, string templateType)
    {
        var rows = new List<CostContextRow>
        {
            new()
            {
                Description = $"{doc.InvoiceNumber ?? doc.InvoiceId} · {doc.LevelName} (due {doc.DueDate:yyyy-MM-dd}, {doc.DaysOverdue}d overdue)",
                Amount = Money(doc.OpenAmount, doc.Currency)
            }
        };
        if (doc.FeeAmount > 0)
            rows.Add(new CostContextRow { Description = "Dunning fee", Amount = Money(doc.FeeAmount, doc.Currency) });
        if (doc.InterestAmount > 0)
            rows.Add(new CostContextRow { Description = "Late interest", Amount = Money(doc.InterestAmount, doc.Currency) });

        return new DocumentContext
        {
            DocumentTemplateType = templateType,
            InvoiceNumber = doc.ReferenceNumber ?? doc.Id ?? "",
            InvoiceCurrency = doc.Currency ?? "EUR",
            StatementDate = doc.IssueDate.ToString("yyyy-MM-dd"),
            DebtorName = doc.PayerName ?? "",
            DebtorBalance = Money(doc.TotalDue, doc.Currency),
            PayerName = doc.PayerName ?? "",
            Costs = rows
        };
    }

    private static string Money(decimal value, string? currency)
        => BillingMoney.Format(value, currency);
}
