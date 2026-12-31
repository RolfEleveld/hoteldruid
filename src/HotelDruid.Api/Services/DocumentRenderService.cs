using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Assembles the DocumentContext from the key-value store and renders HTML templates.
///
/// Template syntax:
///   Scalar tokens  : {{Namespace.Field}}
///   Repeating rows : <!-- FOREACH:ListName -->...{{Row.Field}}...<!-- ENDFOREACH:ListName -->
///
/// Supported list names: Guests, Costs, Payments
/// </summary>
public sealed class DocumentRenderService : IDocumentRenderService
{
    private static readonly Regex ForeachPattern = new(
        @"<!--\s*FOREACH:(?<list>\w+)\s*-->(?<body>.*?)<!--\s*ENDFOREACH:\k<list>\s*-->",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _configStore;
    private readonly ILedgerRepository _ledger;
    private readonly IBookingLedgerIndexRepository _ledgerIndex;
    private readonly IHttpContextAccessor? _http;
    private readonly BookingService? _bookings;

    public DocumentRenderService(
        IKeyValueStore store,
        ISystemConfigurationStore configStore,
        ITariffResolutionService tariffs,
        ILedgerRepository ledger,
        IBookingLedgerIndexRepository ledgerIndex,
        IHttpContextAccessor? httpContextAccessor = null,
        BookingService? bookings = null)
    {
        _store = store;
        _configStore = configStore;
        _ = tariffs;
        _ledger = ledger;
        _ledgerIndex = ledgerIndex;
        _http = httpContextAccessor;
        _bookings = bookings;
    }

    // -----------------------------------------------------------------------
    // Context assembly
    // -----------------------------------------------------------------------

    public async Task<DocumentContext?> BuildContextAsync(string bookingId, int year, string templateType)
    {
        // 1. Load booking
        if (_bookings is not null)
            await _bookings.AssignMissingNumbersAsync();
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        if (booking is null)
            return null;

        // 2. Load primary client
        ClientStorageModel? guest = null;
        if (!string.IsNullOrWhiteSpace(booking.ClientId))
            guest = await _store.GetAsync<ClientStorageModel>("clients", booking.ClientId);
        var bookerId = BookingBill.RecipientId(booking.BookerId, booking.ClientId, templateType);
        var client = guest;
        if (!string.IsNullOrWhiteSpace(bookerId)
            && !string.Equals(bookerId, booking.ClientId, StringComparison.OrdinalIgnoreCase))
            client = await _store.GetAsync<ClientStorageModel>("clients", bookerId) ?? guest;

        // 3. Load room
        RoomStorageModel? room = null;
        if (!string.IsNullOrWhiteSpace(booking.RoomId))
            room = await _store.GetAsync<RoomStorageModel>("rooms", booking.RoomId);

        // 4. Charges and cash movements come from the booking's ledger.
        var ledgerLines = await BookingTransactionProjection.LoadAsync(_ledger, _ledgerIndex, bookingId, DateTime.MinValue, DateTime.MaxValue);
        var chartConfig = await _configStore.GetAsync();
        var chart = AccountChart.ResolveOrUsali(chartConfig?.AccountingStandard, chartConfig?.AccountCodes);
        var totals = BookingLedgerTotals.From(ledgerLines, chart);
        var payments = MovementRows(ledgerLines);

        // 5. Load additional guests
        var guestsIdx = await _store.GetIndexAsync("booking_guests");
        var guests = new List<GuestContextRow>();
        foreach (var kvp in guestsIdx)
        {
            var bg = await _store.GetAsync<BookingGuestStorageModel>("booking_guests", kvp.Value);
            if (bg is null || bg.BookingId != bookingId) continue;
            ClientStorageModel? guestClient = null;
            if (!string.IsNullOrWhiteSpace(bg.ClientId))
                guestClient = await _store.GetAsync<ClientStorageModel>("clients", bg.ClientId);
            guests.Add(BuildGuestRow(bg.GuestNumber ?? 0, guestClient));
        }
        guests.Sort((a, b) => a.GuestNumber.CompareTo(b.GuestNumber));

        var prepaidAmount = Convert.ToDecimal(booking.PrepaidAmount ?? 0);

        // 6. Hotel info from system configuration
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var settings = config.Settings ?? new Dictionary<string, string>();
        var currency = config.DefaultCurrency ?? settings.GetValueOrDefault("Currency", "EUR");
        var presented = PresentCharges(ledgerLines, chart, TaxPolicy.From(settings));

        // 7. Compute nights
        int nights = 0;
        if (booking.ArrivalDate.HasValue && booking.DepartureDate.HasValue)
            nights = (booking.DepartureDate.Value.ToDateTime(TimeOnly.MinValue)
                      - booking.ArrivalDate.Value.ToDateTime(TimeOnly.MinValue)).Days;

        string invoiceNumber;
        string receiptNumber;
        if (InvoiceSeries.IsReceipt(templateType))
        {
            receiptNumber = await InvoiceSeries.EnsureIssuedAsync(_store, _configStore, bookingId, booking, templateType);
            invoiceNumber = booking.IssuedInvoiceNumber ?? booking.PrintedInvoiceNumber ?? "";
        }
        else
        {
            invoiceNumber = await InvoiceSeries.EnsureIssuedAsync(_store, _configStore, bookingId, booking, templateType);
            receiptNumber = "";
        }
        var today = HotelTime.Today(chartConfig?.TimeZoneId);
        var cardLanguage = templateType.EndsWith("-de", StringComparison.OrdinalIgnoreCase) ? "de"
            : templateType.EndsWith("-it", StringComparison.OrdinalIgnoreCase) ? "it"
            : templateType.EndsWith("-es", StringComparison.OrdinalIgnoreCase) ? "es"
            : "en";
        // The guest ledger still carries the charges while the room deposit sits on the deposit account.
        // The bill states what is still to take for the whole stay. A deposit larger than that balance is not a negative bill.
        var due = Math.Max(0, totals.TotalDue - totals.DepositsHeld).ToString("F2", CultureInfo.InvariantCulture);
        var stayLink = StayLink(bookingId);
        var confirmationCode = ConfirmationCode.Format(booking.ConfirmationNumber) ?? string.Empty;
        var confirmationQr = string.IsNullOrWhiteSpace(confirmationCode) ? string.Empty : QrPng.DataUrl(confirmationCode);

        return new DocumentContext
        {
            // Hotel
            HotelName = settings.GetValueOrDefault("HotelName", string.Empty),
            HotelAddress = settings.GetValueOrDefault("HotelAddress", string.Empty),
            HotelCity = settings.GetValueOrDefault("HotelCity", string.Empty),
            HotelPhone = settings.GetValueOrDefault("HotelPhone", string.Empty),
            HotelEmail = settings.GetValueOrDefault("HotelEmail", string.Empty),
            HotelVatNumber = settings.GetValueOrDefault("HotelVatNumber", string.Empty),
            HotelCurrency = currency,

            // Booking
            BookingId = bookingId,
            BookingYear = year,
            BookingArrivalDate = booking.ArrivalDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            BookingDepartureDate = booking.DepartureDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            BookingNights = nights,
            BookingStatus = booking.Status ?? string.Empty,
            BookingNotes = booking.Notes ?? string.Empty,
            BookingReference = BuildBookingReference(booking.ArrivalDate, room?.Name),
            BookingQrCode = BuildQr(stayLink),
            BookingConfirmationCode = confirmationCode,
            BookingConfirmationQrCode = confirmationQr,
            InvoiceNumber = invoiceNumber,
            ReceiptNumber = string.IsNullOrWhiteSpace(receiptNumber) ? "" : " | " + receiptNumber,
            InvoiceQrCode = BuildQr(stayLink),
            PaymentQrCode = BuildQr(stayLink),

            // Client
            ClientLastName = client?.LastName ?? string.Empty,
            ClientFirstName = client?.FirstName ?? string.Empty,
            ClientFullName = FormatFullName(client?.Title, client?.FirstName, client?.LastName),
            ClientTitle = client?.Title ?? string.Empty,
            ClientEmail = GetPrimaryEmail(client),
            ClientPhone = GetPrimaryPhone(client),
            ClientStreet = client?.Street ?? string.Empty,
            ClientStreetNumber = client?.StreetNumber ?? string.Empty,
            ClientCity = client?.City ?? string.Empty,
            ClientPostalCode = client?.PostalCode ?? string.Empty,
            ClientRegion = client?.Region ?? string.Empty,
            ClientNation = client?.Nation ?? string.Empty,
            ClientTaxCode = client?.TaxCode ?? string.Empty,
            ClientVatNumber = client?.VatNumber ?? string.Empty,
            PayerName = FormatFullName(client?.Title, client?.FirstName, client?.LastName),
            PayerStreet = client?.Street ?? string.Empty,
            PayerStreetNumber = client?.StreetNumber ?? string.Empty,
            PayerPostalCode = client?.PostalCode ?? string.Empty,
            PayerCity = client?.City ?? string.Empty,
            PayerRegion = client?.Region ?? string.Empty,
            PayerCountry = client?.Nation ?? string.Empty,
            PayerVatNumber = client?.VatNumber ?? string.Empty,
            PayerTaxCode = client?.TaxCode ?? string.Empty,
            PayerCodiceFiscale = client?.TaxCode ?? string.Empty,
            PayerNif = client?.TaxCode ?? string.Empty,
            InvoicePeriodStart = booking.ArrivalDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            InvoicePeriodEnd = booking.DepartureDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            InvoiceServicePeriod = (booking.ArrivalDate?.ToString("yyyy-MM-dd") ?? "") + " – " + (booking.DepartureDate?.ToString("yyyy-MM-dd") ?? ""),
            InvoiceIssueDate = today.ToString("yyyy-MM-dd"),
            InvoiceDocumentType = templateType switch
            {
                "fattura" => "Fattura",
                "factura" => "Factura",
                "rechnung" => "Rechnung",
                "ricevuta" => "Ricevuta",
                "recibo" => "Recibo",
                "quittung" => "Quittung",
                "receipt" => "Receipt",
                _ => "Invoice"
            },
            ClientGender = client?.Gender ?? string.Empty,
            ClientDateOfBirth = client?.DateOfBirth?.ToString("yyyy-MM-dd") ?? string.Empty,
            ClientNationality = client?.Nationality ?? string.Empty,
            ClientDocumentNumber = client?.DocumentNumber ?? string.Empty,

            // Room
            RoomName = room?.Name ?? string.Empty,
            RoomFloor = room?.FloorNumber ?? string.Empty,
            RoomHouseNumber = room?.HouseNumber ?? string.Empty,
            RoomCapacity = room?.Capacity ?? 0,

            // Financial
            InvoicePrepaidAmount = prepaidAmount.ToString("F2", CultureInfo.InvariantCulture),
            InvoicePaymentsTotal = totals.PaymentsTotal.ToString("F2", CultureInfo.InvariantCulture),
            InvoiceRefundsTotal = totals.RefundsTotal.ToString("F2", CultureInfo.InvariantCulture),
            InvoiceDepositsHeld = totals.DepositsHeld.ToString("F2", CultureInfo.InvariantCulture),
            InvoiceTotalDue = due,
            InvoiceTotalAmount = totals.ChargesTotal.ToString("F2", CultureInfo.InvariantCulture),
            InvoiceCurrency = currency,
            TaxNotice = presented.Notice,
            TaxNoticeDe = presented.NoticeDe,

            // Meta
            DocumentToday = today.ToString("yyyy-MM-dd"),
            DocumentTemplateType = templateType,
            DocumentFileUntilNote = FilingRetention.Note(config.RegistrationStandard, booking.DepartureDate, today, cardLanguage),
            BusinessEInvoice = config.BusinessEInvoice,

            // Lists
            Guests = guests,
            Costs = presented.Costs,
            Payments = payments,
            Taxes = presented.Recap,
            TaxLines = presented.Lines
        };
    }

    private readonly record struct ChargePresentation(
        List<CostContextRow> Costs,
        List<TaxLineContextRow> Lines,
        List<TaxContextRow> Recap,
        string Notice,
        string NoticeDe);

    private static ChargePresentation PresentCharges(IEnumerable<LedgerEntry> lines, AccountChart chart, TaxPolicy tax)
    {
        var costs = new List<CostContextRow>();
        var taxLines = new List<TaxLineContextRow>();
        var buckets = new Dictionary<(string Label, string Rate), (decimal Net, decimal Tax, decimal Gross)>();

        foreach (var group in lines.GroupBy(JournalKey))
        {
            var room = SumAccount(group, chart.RoomRevenue);
            var other = SumAccount(group, chart.OtherIncome);
            var postedTax = SumAccount(group, chart.OutputTax);
            var city = SumAccount(group, chart.CityTax);
            if (room == 0 && other == 0 && postedTax == 0 && city == 0)
                continue;

            var described = group.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line.Notes)) ?? group.First();
            var description = described.Notes ?? string.Empty;
            var showNet = !tax.Inclusive && postedTax != 0;
            if (room != 0 || (postedTax != 0 && other == 0 && city == 0))
            {
                var gross = room + (other == 0 ? postedTax : 0m);
                costs.Add(Cost(description, showNet ? room : gross));
                AddRecap(buckets, "Stay / Übernachtung", tax.Stay, room, other == 0 ? postedTax : 0m, tax.Inclusive);
            }

            if (other != 0)
            {
                var gross = other + (room == 0 ? postedTax : 0m);
                costs.Add(Cost(description, showNet ? other : gross));
                AddRecap(buckets, "Other / Übrige", tax.Product ?? tax.Stay, other, room == 0 ? postedTax : 0m, tax.Inclusive);
            }

            if (city != 0)
            {
                costs.Add(Cost(string.IsNullOrWhiteSpace(description) ? "City tax / Ortstaxe" : description, city));
                AddCity(buckets, city);
            }

            if (showNet && postedTax != 0)
            {
                var rate = CloseRate(room + other, postedTax, tax.Stay);
                taxLines.Add(new TaxLineContextRow
                {
                    Label = $"VAT {rate} / MwSt. {rate}",
                    Amount = Money(postedTax)
                });
            }
        }

        var recap = tax.Inclusive
            ? buckets.Select(pair => new TaxContextRow
            {
                Label = pair.Key.Label,
                Rate = pair.Key.Rate,
                Net = Money(pair.Value.Net),
                Tax = Money(pair.Value.Tax),
                Gross = Money(pair.Value.Gross)
            }).ToList()
            : [];

        var hasTax = recap.Any(row => row.Tax != "0.00") || taxLines.Count > 0;
        var notice = hasTax && tax.Inclusive
            ? "Prices include tax at the rates below. The tax is not added again."
            : taxLines.Count > 0
                ? "Tax is added at the rates below."
                : string.Empty;
        var noticeDe = hasTax && tax.Inclusive
            ? "Die Preise enthalten die Steuer zu den Sätzen unten. Die Steuer wird nicht noch einmal hinzugerechnet."
            : taxLines.Count > 0
                ? "Die Steuer wird zu den Preisen hinzugerechnet."
                : string.Empty;
        return new ChargePresentation(costs, taxLines, recap, notice, noticeDe);
    }

    private static void AddRecap(
        Dictionary<(string Label, string Rate), (decimal Net, decimal Tax, decimal Gross)> buckets,
        string label,
        decimal? rate,
        decimal netOrGross,
        decimal postedTax,
        bool inclusive)
    {
        if (netOrGross == 0 && postedTax == 0)
            return;
        decimal net;
        decimal tax;
        decimal gross;
        string shown;
        if (postedTax != 0)
        {
            net = netOrGross;
            tax = postedTax;
            gross = net + tax;
            shown = CloseRate(net, tax, rate);
        }
        else if (inclusive && rate is > 0)
        {
            gross = netOrGross;
            var split = StayTax.Split(gross, rate, true);
            net = split.Net;
            tax = split.Tax;
            shown = RateText(rate.Value);
        }
        else
        {
            gross = netOrGross;
            net = netOrGross;
            tax = 0m;
            shown = "—";
        }

        var key = (label, shown);
        buckets.TryGetValue(key, out var current);
        buckets[key] = (current.Net + net, current.Tax + tax, current.Gross + gross);
    }

    private static void AddCity(Dictionary<(string Label, string Rate), (decimal Net, decimal Tax, decimal Gross)> buckets, decimal amount)
    {
        var key = ("City tax / Ortstaxe", "—");
        buckets.TryGetValue(key, out var current);
        buckets[key] = (current.Net + amount, current.Tax, current.Gross + amount);
    }

    private static string CloseRate(decimal net, decimal tax, decimal? expected)
    {
        if (net == 0)
            return "—";
        var computed = StayTax.Round(tax / net * 100m);
        if (expected is > 0 && Math.Abs(computed - expected.Value) < 0.06m)
            return RateText(expected.Value);
        return RateText(computed);
    }

    private static string RateText(decimal rate)
        => rate.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private static CostContextRow Cost(string description, decimal amount)
        => new()
        {
            Description = description,
            Amount = Money(amount),
            TariffId = string.Empty
        };

    private static string Money(decimal amount)
        => amount.ToString("F2", CultureInfo.InvariantCulture);

    private static decimal SumAccount(IEnumerable<LedgerEntry> lines, string account)
        => lines.Where(line => line.AccountCode == account).Sum(line => line.Credit - line.Debit);

    private static List<PaymentContextRow> MovementRows(IEnumerable<LedgerEntry> lines)
    {
        var rows = new List<PaymentContextRow>();
        foreach (var group in lines.GroupBy(JournalKey))
        {
            var ordered = group.ToList();
            var kind = ordered.Select(line => line.EntryType).FirstOrDefault(IsCashMovement);
            if (kind is null)
                continue;
            var amount = ordered.Max(line => line.Debit > 0 ? line.Debit : line.Credit);
            var signed = kind.Contains("refund", StringComparison.OrdinalIgnoreCase) ? -amount : amount;
            var described = ordered.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line.Notes)) ?? ordered[0];
            rows.Add(new PaymentContextRow
            {
                Amount = signed.ToString("F2", CultureInfo.InvariantCulture),
                Date = described.Timestamp == default ? string.Empty : described.Timestamp.ToString("yyyy-MM-dd"),
                Method = kind,
                Description = described.Notes ?? kind,
                Type = kind
            });
        }
        return rows;
    }

    private static bool IsCashMovement(string? entryType)
    {
        return string.Equals(entryType, "booking_payment", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entryType, "booking_deposit", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entryType, "booking_prepaid", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entryType, "booking_refund", StringComparison.OrdinalIgnoreCase);
    }

    private static string JournalKey(LedgerEntry line)
        => string.IsNullOrWhiteSpace(line.JournalId) ? line.Id ?? string.Empty : line.JournalId;

    // -----------------------------------------------------------------------
    // Rendering
    // -----------------------------------------------------------------------

    public string RenderHtml(string templateContent, DocumentContext ctx)
    {
        // First expand FOREACH blocks
        var result = ForeachPattern.Replace(templateContent, match =>
        {
            var listName = match.Groups["list"].Value;
            var body = match.Groups["body"].Value;
            return listName switch
            {
                "Guests" => ExpandList(body, ctx.Guests, ExpandGuestTokens),
                "Costs" => ExpandList(body, ctx.Costs, ExpandCostTokens),
                "Payments" => ExpandList(body, ctx.Payments, ExpandPaymentTokens),
                "Taxes" => ExpandList(body, ctx.Taxes, ExpandTaxTokens),
                "TaxLines" => ExpandList(body, ctx.TaxLines, ExpandTaxLineTokens),
                _ => string.Empty
            };
        });

        result = ApplyOptionalBlocks(result, field => ScalarValue(ctx, field));
        result = ApplyScalarTokens(result, ctx);
        return result;
    }

    public (string content, string contentType, string filename) ApplyFormat(
        string renderedHtml, DocumentContext ctx, DocumentFormat format)
    {
        var safeType = SafeFilename(ctx.DocumentTemplateType);
        var safeId = SafeFilename(ctx.BookingId);

        return format switch
        {
            DocumentFormat.Print => (InjectPrintScript(renderedHtml), "text/html; charset=utf-8",
                $"{safeType}-{safeId}.html"),

            DocumentFormat.Doc => (renderedHtml, "application/msword",
                $"{safeType}-{safeId}.doc"),

            DocumentFormat.Eml => (DeskMail.Build(renderedHtml, ctx), "message/rfc822",
                $"{safeType}-{safeId}.eml"),

            _ => (renderedHtml, "text/html; charset=utf-8", $"{safeType}-{safeId}.html")
        };
    }

    // -----------------------------------------------------------------------
    // Token substitution helpers
    // -----------------------------------------------------------------------

    private static string ApplyScalarTokens(string html, DocumentContext ctx)
    {
        return html
            // Hotel
            .Replace("{{Hotel.Name}}", Encode(ctx.HotelName))
            .Replace("{{Hotel.Address}}", Encode(ctx.HotelAddress))
            .Replace("{{Hotel.City}}", Encode(ctx.HotelCity))
            .Replace("{{Hotel.Phone}}", Encode(ctx.HotelPhone))
            .Replace("{{Hotel.Email}}", Encode(ctx.HotelEmail))
            .Replace("{{Hotel.VatNumber}}", Encode(ctx.HotelVatNumber))
            .Replace("{{Hotel.Currency}}", Encode(ctx.HotelCurrency))
            // Booking
            .Replace("{{Booking.Reference}}", Encode(ctx.BookingReference))
            .Replace("{{Booking.QrCode}}", ctx.BookingQrCode)
            .Replace("{{Booking.ConfirmationCode}}", Encode(ctx.BookingConfirmationCode))
            .Replace("{{Booking.ConfirmationQrCode}}", ctx.BookingConfirmationQrCode)
            .Replace("{{Invoice.Number}}", Encode(ctx.InvoiceNumber))
            .Replace("{{Receipt.Number}}", Encode(ctx.ReceiptNumber))
            .Replace("{{Invoice.QrCode}}", ctx.InvoiceQrCode)
            .Replace("{{Payment.QrCode}}", ctx.PaymentQrCode)
            .Replace("{{Booking.Id}}", Encode(ctx.BookingId))
            .Replace("{{Booking.Year}}", ctx.BookingYear.ToString())
            .Replace("{{Booking.ArrivalDate}}", Encode(ctx.BookingArrivalDate))
            .Replace("{{Booking.DepartureDate}}", Encode(ctx.BookingDepartureDate))
            .Replace("{{Booking.Nights}}", ctx.BookingNights.ToString())
            .Replace("{{Booking.Status}}", Encode(ctx.BookingStatus))
            .Replace("{{Booking.Notes}}", Encode(ctx.BookingNotes))
            // Client
            .Replace("{{Client.LastName}}", Encode(ctx.ClientLastName))
            .Replace("{{Client.FirstName}}", Encode(ctx.ClientFirstName))
            .Replace("{{Client.FullName}}", Encode(ctx.ClientFullName))
            .Replace("{{Client.Title}}", Encode(ctx.ClientTitle))
            .Replace("{{Client.Email}}", Encode(ctx.ClientEmail))
            .Replace("{{Client.Phone}}", Encode(ctx.ClientPhone))
            .Replace("{{Client.Street}}", Encode(ctx.ClientStreet))
            .Replace("{{Client.StreetNumber}}", Encode(ctx.ClientStreetNumber))
            .Replace("{{Client.City}}", Encode(ctx.ClientCity))
            .Replace("{{Client.PostalCode}}", Encode(ctx.ClientPostalCode))
            .Replace("{{Client.Region}}", Encode(ctx.ClientRegion))
            .Replace("{{Client.Nation}}", Encode(ctx.ClientNation))
            .Replace("{{Client.TaxCode}}", Encode(ctx.ClientTaxCode))
            .Replace("{{Client.VatNumber}}", Encode(ctx.ClientVatNumber))
            .Replace("{{Client.Gender}}", Encode(ctx.ClientGender))
            .Replace("{{Client.DateOfBirth}}", Encode(ctx.ClientDateOfBirth))
            .Replace("{{Client.Nationality}}", Encode(ctx.ClientNationality))
            .Replace("{{Client.DocumentNumber}}", Encode(ctx.ClientDocumentNumber))
            // Room
            .Replace("{{Invoice.PrepaidAmount}}", Encode(ctx.InvoicePrepaidAmount))
            .Replace("{{Invoice.PaymentsTotal}}", Encode(ctx.InvoicePaymentsTotal))
            .Replace("{{Invoice.RefundsTotal}}", Encode(ctx.InvoiceRefundsTotal))
            .Replace("{{Invoice.DepositsHeld}}", Encode(ctx.InvoiceDepositsHeld))
            .Replace("{{Invoice.TotalDue}}", Encode(ctx.InvoiceTotalDue))
            .Replace("{{Invoice.DeliverTo}}", ctx.DeliverToHtml)
            .Replace("{{Room.Name}}", Encode(ctx.RoomName))
            .Replace("{{Room.Floor}}", Encode(ctx.RoomFloor))
            .Replace("{{Room.HouseNumber}}", Encode(ctx.RoomHouseNumber))
            .Replace("{{Room.Capacity}}", ctx.RoomCapacity.ToString())
            // Financial
            .Replace("{{Invoice.TotalAmount}}", Encode(ctx.InvoiceTotalAmount))
            .Replace("{{Invoice.Currency}}", Encode(ctx.InvoiceCurrency))
            .Replace("{{Invoice.DocumentType}}", Encode(ctx.InvoiceDocumentType))
            .Replace("{{Invoice.State}}", Encode(ctx.InvoiceState))
            .Replace("{{Invoice.IssueDate}}", Encode(ctx.InvoiceIssueDate))
            .Replace("{{Invoice.DueDate}}", Encode(ctx.InvoiceDueDate))
            .Replace("{{Statement.Date}}", Encode(ctx.StatementDate))
            .Replace("{{Debtor.Name}}", Encode(ctx.DebtorName))
            .Replace("{{Debtor.Balance}}", Encode(ctx.DebtorBalance))
            .Replace("{{Aging.Current}}", Encode(ctx.AgingCurrent))
            .Replace("{{Aging.Days30}}", Encode(ctx.Aging30))
            .Replace("{{Aging.Days60}}", Encode(ctx.Aging60))
            .Replace("{{Aging.Days90}}", Encode(ctx.Aging90))
            .Replace("{{Invoice.PeriodStart}}", Encode(ctx.InvoicePeriodStart))
            .Replace("{{Invoice.PeriodEnd}}", Encode(ctx.InvoicePeriodEnd))
            .Replace("{{Invoice.ServicePeriod}}", Encode(ctx.InvoiceServicePeriod))
            .Replace("{{Invoice.RelatedNumber}}", Encode(ctx.InvoiceRelatedNumber))
            .Replace("{{Payer.Kind}}", Encode(ctx.PayerKind))
            .Replace("{{Payer.Name}}", Encode(ctx.PayerName))
            .Replace("{{Payer.Street}}", Encode(ctx.PayerStreet))
            .Replace("{{Payer.StreetNumber}}", Encode(ctx.PayerStreetNumber))
            .Replace("{{Payer.PostalCode}}", Encode(ctx.PayerPostalCode))
            .Replace("{{Payer.City}}", Encode(ctx.PayerCity))
            .Replace("{{Payer.Region}}", Encode(ctx.PayerRegion))
            .Replace("{{Payer.Country}}", Encode(ctx.PayerCountry))
            .Replace("{{Payer.VatNumber}}", Encode(ctx.PayerVatNumber))
            .Replace("{{Payer.TaxCode}}", Encode(ctx.PayerTaxCode))
            .Replace("{{Payer.CodiceFiscale}}", Encode(ctx.PayerCodiceFiscale))
            .Replace("{{Payer.SdiCode}}", Encode(ctx.PayerSdiCode))
            .Replace("{{Payer.Pec}}", Encode(ctx.PayerPec))
            .Replace("{{Payer.Nif}}", Encode(ctx.PayerNif))
            .Replace("{{Booker.Name}}", Encode(ctx.BookerName))
            .Replace("{{Tax.Notice}}", Encode(ctx.TaxNotice))
            .Replace("{{Tax.NoticeDe}}", Encode(ctx.TaxNoticeDe))
            // Meta
            .Replace("{{Document.Today}}", Encode(ctx.DocumentToday))
            .Replace("{{Document.FileUntilNote}}", Encode(ctx.DocumentFileUntilNote))
            .Replace("{{Document.TemplateType}}", Encode(ctx.DocumentTemplateType));
    }

    private static string ExpandList<T>(string bodyTemplate, IReadOnlyList<T> rows,
        Func<string, T, string> expander)
    {
        if (rows.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        foreach (var row in rows)
            sb.Append(expander(bodyTemplate, row));
        return sb.ToString();
    }

    private static string ExpandGuestTokens(string body, GuestContextRow g) =>
        body
            .Replace("{{Guest.GuestNumber}}", g.GuestNumber.ToString())
            .Replace("{{Guest.FullName}}", Encode(g.FullName))
            .Replace("{{Guest.LastName}}", Encode(g.LastName))
            .Replace("{{Guest.FirstName}}", Encode(g.FirstName))
            .Replace("{{Guest.Email}}", Encode(g.Email))
            .Replace("{{Guest.Phone}}", Encode(g.Phone))
            .Replace("{{Guest.Nationality}}", Encode(g.Nationality))
            .Replace("{{Guest.DateOfBirth}}", Encode(g.DateOfBirth));

    private static string ExpandCostTokens(string body, CostContextRow c) =>
        body
            .Replace("{{Cost.Description}}", Encode(c.Description))
            .Replace("{{Cost.Amount}}", Encode(c.Amount))
            .Replace("{{Cost.TariffId}}", Encode(c.TariffId));

    private static readonly System.Text.RegularExpressions.Regex OptionalPattern = new(
        @"<!--\s*IF:(?<field>[\w.]+)\s*-->(?<body>.*?)<!--\s*ENDIF:\k<field>\s*-->",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string ApplyOptionalBlocks(string html, Func<string, string> valueOf)
        => OptionalPattern.Replace(html, match =>
            string.IsNullOrWhiteSpace(valueOf(match.Groups["field"].Value)) ? string.Empty : match.Groups["body"].Value);

    private static string ScalarValue(DocumentContext ctx, string field) => field switch
    {
        "Invoice.RelatedNumber" => ctx.InvoiceRelatedNumber,
        "Invoice.State" => ctx.InvoiceState,
        "Invoice.PrepaidAmount" => ctx.InvoicePrepaidAmount,
        "Payer.Kind" => ctx.PayerKind,
        "Payer.VatNumber" => ctx.PayerVatNumber,
        "Payer.TaxCode" => ctx.PayerTaxCode,
        "Payer.CodiceFiscale" => ctx.PayerCodiceFiscale,
        "Payer.SdiCode" => ctx.PayerSdiCode,
        "Payer.Pec" => ctx.PayerPec,
        "Payer.Nif" => ctx.PayerNif,
        "Payer.Street" => ctx.PayerStreet,
        "Booker.Name" => ctx.BookerName,
        "Invoice.DeliverTo" => ctx.DeliverToHtml,
        "Invoice.DueDate" => ctx.InvoiceDueDate,
        "Client.TaxCode" => ctx.ClientTaxCode,
        "Client.VatNumber" => ctx.ClientVatNumber,
        _ => "set"
    };

    private static string ExpandTaxTokens(string body, TaxContextRow row) =>
        ApplyOptionalBlocks(body, field => field switch
        {
            "Tax.ExemptionReason" => row.ExemptionReason,
            "Tax.Category" => row.Category,
            _ => "set"
        })
            .Replace("{{Tax.Label}}", Encode(row.Label))
            .Replace("{{Tax.Rate}}", Encode(row.Rate))
            .Replace("{{Tax.Net}}", Encode(row.Net))
            .Replace("{{Tax.Tax}}", Encode(row.Tax))
            .Replace("{{Tax.Gross}}", Encode(row.Gross))
            .Replace("{{Tax.Category}}", Encode(row.Category))
            .Replace("{{Tax.ExemptionReason}}", Encode(row.ExemptionReason));

    private static string ExpandTaxLineTokens(string body, TaxLineContextRow row) =>
        body
            .Replace("{{TaxLine.Label}}", Encode(row.Label))
            .Replace("{{TaxLine.Amount}}", Encode(row.Amount));

    private static string ExpandPaymentTokens(string body, PaymentContextRow p) =>
        body
            .Replace("{{Payment.Amount}}", Encode(p.Amount))
            .Replace("{{Payment.Date}}", Encode(p.Date))
            .Replace("{{Payment.Method}}", Encode(p.Method))
            .Replace("{{Payment.Description}}", Encode(p.Description))
            .Replace("{{Payment.Type}}", Encode(p.Type));

    private static string BuildBookingReference(DateOnly? arrival, string? roomName)
    {
        var date = arrival?.ToString("yyyy-MM-dd") ?? string.Empty;
        var room = string.IsNullOrWhiteSpace(roomName) ? string.Empty : roomName.Trim();
        if (date.Length == 0) return room;
        if (room.Length == 0) return date;
        return $"{date} / {room}";
    }

    private string StayLink(string bookingId)
    {
        var request = _http?.HttpContext?.Request;
        return DeskLink.Booking(DeskLink.Origin(request?.Scheme, request?.Host.Value), bookingId);
    }

    private static string BuildQr(string payload)
    {
        return QrPng.DataUrl(payload);
    }

    // -----------------------------------------------------------------------
    // Format builders
    // -----------------------------------------------------------------------

    private static string InjectPrintScript(string html)
    {
        const string script = "<script>window.addEventListener('load',function(){window.print();});</script>";
        var idx = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return idx >= 0
            ? html.Insert(idx, script)
            : html + script;
    }


    // -----------------------------------------------------------------------
    // Private utilities
    // -----------------------------------------------------------------------

    private static string Encode(string value) =>
        System.Net.WebUtility.HtmlEncode(value);

    private static string FormatFullName(string? title, string? first, string? last)
    {
        var parts = new[] { title, first, last }.Where(p => !string.IsNullOrWhiteSpace(p));
        return string.Join(" ", parts);
    }

    private static GuestContextRow BuildGuestRow(int number, ClientStorageModel? c) =>
        new()
        {
            GuestNumber = number,
            LastName = c?.LastName ?? string.Empty,
            FirstName = c?.FirstName ?? string.Empty,
            FullName = FormatFullName(c?.Title, c?.FirstName, c?.LastName),
            Email = GetPrimaryEmail(c),
            Phone = GetPrimaryPhone(c),
            Nationality = c?.Nationality ?? string.Empty,
            DateOfBirth = c?.DateOfBirth?.ToString("yyyy-MM-dd") ?? string.Empty
        };

    private static string GetPrimaryPhone(ClientStorageModel? client)
    {
        if (client is null)
            return string.Empty;

        var candidate = client.Phones?.FirstOrDefault(phone => !string.IsNullOrWhiteSpace(phone));
        if (!string.IsNullOrWhiteSpace(candidate))
            return candidate.Trim();

        return client.Phone ?? client.Phone2 ?? client.Phone3 ?? string.Empty;
    }

    private static string GetPrimaryEmail(ClientStorageModel? client)
    {
        if (client is null)
            return string.Empty;

        var candidate = client.Emails?.FirstOrDefault(email => !string.IsNullOrWhiteSpace(email));
        if (!string.IsNullOrWhiteSpace(candidate))
            return candidate.Trim();

        return client.Email ?? client.Email2 ?? client.Email3 ?? string.Empty;
    }

    private static string SafeFilename(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? "document"
            : Regex.Replace(value, @"[^a-zA-Z0-9\-_]", "-");
}
