using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    public const string PrepaymentPaymentCollection = "billing_prepayment_payments";

    public static bool IsInvoiceOrFinal(string? type)
        => string.Equals(type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, BillingDocumentType.FinalInvoice, StringComparison.OrdinalIgnoreCase);

    public static bool IsPrepayment(string? type)
        => string.Equals(type, BillingDocumentType.PrepaymentInvoice, StringComparison.OrdinalIgnoreCase);

    public async Task<BillingDocumentDto> CreatePrepaymentDraftAsync(BillingPrepaymentRequest request)
    {
        if (request is null)
            throw new BillingException("A prepayment request is required.");
        if (request.Amount is null && request.Percent is null)
            throw new BillingException("Specify either an amount or a percentage for the prepayment.");
        if (request.Amount is not null && request.Percent is not null)
            throw new BillingException("Specify either an amount or a percentage, not both.");
        if (request.Amount is <= 0)
            throw new BillingException("Prepayment amount must be greater than zero.");
        if (request.Percent is <= 0 or > 100)
            throw new BillingException("Prepayment percentage must be between 0 and 100.");

        await RecoverWriteAheadAsync();

        string? bookingId = request.BookingId;
        int year = request.Year;
        string? groupKey = string.IsNullOrWhiteSpace(request.GroupKey) ? null : request.GroupKey.Trim();
        string? folioId = string.IsNullOrWhiteSpace(request.FolioId) ? null : request.FolioId.Trim();
        List<string>? bookingIds = null;

        if (!string.IsNullOrWhiteSpace(folioId))
        {
            var folioObj = await _store.GetAsync<BillingFolioStorage>(FolioCollection, folioId)
                ?? throw new BillingException("Folio not found.", 404);
            bookingId ??= folioObj.BookingId;
            if (year <= 0) year = folioObj.Year;
            groupKey ??= folioObj.GroupKey;
        }

        BookingStorageModel booking;
        if (!string.IsNullOrWhiteSpace(groupKey))
        {
            var members = await GroupMembersAsync(groupKey);
            if (members.Count == 0)
                throw new BillingException("Group not found.", 404);
            var lead = members.OrderBy(r => r.Booking.ChannelRoomIndex ?? 0).ThenBy(r => r.Booking.ArrivalDate).First();
            bookingId ??= lead.Id;
            if (year <= 0) year = lead.Booking.Year;
            booking = lead.Booking;
            bookingIds = members.Select(m => m.Id).ToList();
            await EnsureGroupFoliosAsync(groupKey);
            folioId ??= GroupFolioId(groupKey);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(bookingId) || year <= 0)
                throw new BillingException("A booking year and id, folio, or group key is required.");
            booking = await LoadBookingAsync(bookingId, year);
            await EnsureBookingFoliosAsync(bookingId, year);
            folioId ??= await ResolveInvoiceFolioAsync(bookingId, year, null);
        }

        var folio = await _store.GetAsync<BillingFolioStorage>(FolioCollection, folioId)
            ?? throw new BillingException("Folio not found.", 404);
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var currency = First(request.Currency, config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var baseCurrency = First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var rate = request.ExchangeRate is > 0 ? request.ExchangeRate.Value : 1m;
        var propertyId = await PropertyIdAsync(booking);

        (string? Id, BillingPartySnapshotStorage Snapshot) payer;
        if (!string.IsNullOrWhiteSpace(groupKey))
        {
            var group = await LoadOrCreateGroupAsync(groupKey);
            payer = await ResolveGroupPayerAsync(group, booking, First(request.PayerId, folio.PayerId));
        }
        else
        {
            payer = await ResolveFolioPayerAsync(booking, First(request.PayerId, folio.PayerId));
        }

        var taxPolicy = TaxPolicy.From(config.Settings);
        var vatOnAdvance = request.VatOnPrepayments ?? ResolveVatOnPrepayments(config, propertyId);

        // Determine the stay/chargeable base for percent calculation and VAT rate
        var charges = !string.IsNullOrWhiteSpace(groupKey)
            ? (await ChargesForGroupAsync(groupKey)).Where(r => string.Equals(r.Charge.FolioId, folioId, StringComparison.OrdinalIgnoreCase)).ToList()
            : (await ChargesForFolioAsync(folioId)).Where(r => string.Equals(r.Charge.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)).ToList();

        var stayCharges = charges.Where(r => !r.Charge.CityTax && r.Charge.Gross > 0).ToList();
        var stayRate = request.TaxRate
            ?? stayCharges.FirstOrDefault(r => r.Charge.TaxRate > 0).Charge?.TaxRate
            ?? taxPolicy.Stay
            ?? 0m;

        decimal net;
        decimal tax;
        decimal gross;
        string taxCategory;
        decimal appliedRate;
        string? exemptionReason = null;

        if (request.Percent is not null)
        {
            var baseGross = stayCharges.Sum(r => r.Charge.Gross);
            if (baseGross <= 0 && booking.TariffTotalPrice is > 0)
            {
                var (g, _, _) = BillingMoney.Split((decimal)booking.TariffTotalPrice.Value, taxPolicy.Stay, taxPolicy.Inclusive, currency);
                baseGross = g;
            }
            if (baseGross <= 0)
                throw new BillingException("No chargeable stay amount found to compute prepayment percentage.");

            var targetGross = BillingMoney.Round(baseGross * request.Percent.Value / 100m, currency);
            if (targetGross <= 0)
                throw new BillingException("Computed prepayment amount must be greater than zero.");

            if (vatOnAdvance && stayRate > 0)
            {
                (gross, net, tax) = BillingMoney.Split(targetGross, stayRate, inclusive: true, currency);
                taxCategory = BillingTaxCategory.Standard;
                appliedRate = stayRate;
            }
            else if (vatOnAdvance)
            {
                gross = net = targetGross;
                tax = 0;
                taxCategory = BillingTaxCategory.Zero;
                appliedRate = 0;
            }
            else
            {
                gross = net = targetGross;
                tax = 0;
                taxCategory = BillingTaxCategory.OutsideScope;
                appliedRate = 0;
                exemptionReason = "Advance deposit without VAT";
            }
        }
        else
        {
            var quoted = BillingMoney.Round(request.Amount!.Value, currency);
            if (vatOnAdvance && stayRate > 0)
            {
                (gross, net, tax) = BillingMoney.Split(quoted, stayRate, taxPolicy.Inclusive, currency);
                taxCategory = BillingTaxCategory.Standard;
                appliedRate = stayRate;
            }
            else if (vatOnAdvance)
            {
                gross = net = quoted;
                tax = 0;
                taxCategory = BillingTaxCategory.Zero;
                appliedRate = 0;
            }
            else
            {
                gross = net = quoted;
                tax = 0;
                taxCategory = BillingTaxCategory.OutsideScope;
                appliedRate = 0;
                exemptionReason = "Advance deposit without VAT";
            }
        }

        var line = new BillingLineStorage
        {
            Description = string.IsNullOrWhiteSpace(request.Description) ? "Prepayment / Deposit" : request.Description.Trim(),
            Quantity = 1,
            UnitAmount = taxPolicy.Inclusive || !vatOnAdvance ? gross : net,
            Net = net,
            Tax = tax,
            Gross = gross,
            TaxCategory = taxCategory,
            TaxRate = appliedRate,
            ExemptionReason = exemptionReason,
            CityTax = false,
            BaseNet = BillingMoney.ToBase(net, rate, baseCurrency),
            BaseTax = BillingMoney.ToBase(tax, rate, baseCurrency),
            BaseGross = BillingMoney.ToBase(gross, rate, baseCurrency),
            ChargeKind = LedgerChargeKind.Prepayment
        };

        var document = new BillingDocumentStorage
        {
            Type = BillingDocumentType.PrepaymentInvoice,
            State = BillingDocumentState.Draft,
            BookingId = bookingId,
            Year = year,
            FolioId = folioId,
            GroupKey = groupKey,
            BookingIds = bookingIds,
            PropertyId = propertyId,
            FiscalYear = booking.Year > 0 ? booking.Year : _clock.UtcNow.Year,
            PayerId = payer.Id,
            PayerExplicit = !string.IsNullOrWhiteSpace(request.PayerId),
            Currency = currency,
            BaseCurrency = baseCurrency,
            ExchangeRate = rate,
            CurrencyDecimals = BillingMoney.Decimals(currency),
            CreatedUtc = _clock.UtcNow,
            Payer = payer.Snapshot,
            Seller = SellerFrom(config),
            PrepaidAmount = 0,
            ArrivalDate = booking.ActualArrivalDate ?? booking.ArrivalDate,
            DepartureDate = booking.ActualDepartureDate ?? booking.DepartureDate,
            InvoiceRecipient = await ResolveRecipientAsync(booking, payer.Snapshot),
            Lines = [line]
        };

        BillingTax.StampTotals(document);
        var id = await _store.CreateAsync(DocumentCollection, DocumentIndexName(document), document);
        return await ToDocumentDtoAsync(id, document);
    }

    public async Task<BillingDocumentDto> CreateFinalDraftAsync(BillingDraftRequest request)
    {
        var finalRequest = request with { Type = BillingDocumentType.FinalInvoice };
        return await CreateDraftFromFolioAsync(finalRequest);
    }

    private async Task<BillingDocumentDto> IssuePrepaymentAsync(string id, BillingDocumentStorage stored, BillingIssueRequest? request, string idempotency)
    {
        if (stored.Lines.Count == 0 || stored.GrossTotal <= 0)
            throw new BillingException("A prepayment invoice gross must be greater than zero.");
        if (stored.Lines.Any(line => line.Gross < 0 || line.Net < 0 || line.Tax < 0))
            throw new BillingException("A prepayment invoice cannot contain a negative line.");

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var allocated = await _sequences.AllocateAsync(
            stored.PropertyId ?? "hotel",
            BillingDocumentType.PrepaymentInvoice,
            stored.FiscalYear,
            config.BillingNumberPrefix,
            config.BillingNumberFormat);

        var clerk = First(request?.CreatedBy, RequestActor.KnownName(_http?.HttpContext), "billing");
        stored.Number = allocated.Number;
        stored.State = BillingDocumentState.Issued;
        stored.IssuedUtc = _clock.UtcNow;
        stored.IssuedBy = clerk;
        stored.IdempotencyKey = idempotency;
        stored.Seller = SellerFrom(config);
        if (!string.IsNullOrWhiteSpace(stored.PayerId))
        {
            var payer = await _store.GetAsync<BillingPayerStorage>(PayerCollection, stored.PayerId);
            if (payer is not null)
                stored.Payer = Snapshot(payer);
        }

        await StampDebtorDueDateAsync(stored);

        var snapshot = ToSnapshot(id, stored);
        if (!await _store.ExistsAsync(IssuedCollection, id))
            await _store.PutAsync(IssuedCollection, id, snapshot, indexKey: id);
        await _store.UpdateAsync(DocumentCollection, id, stored);

        await EnsurePostedAsync(id, stored);
        await ApplyDebtorIssueAsync(id, stored);
        await SettleIssuedDocumentAsync(id);
        return await ToDocumentDtoAsync(id, stored);
    }

    public async Task<BillingPrepaymentPaymentDto> RecordPrepaymentPaymentAsync(string documentId, BillingPrepaymentPaymentRequest request)
    {
        if (request is null || request.Amount <= 0)
            throw new BillingException("A positive payment amount is required.");

        await RecoverWriteAheadAsync();
        var document = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, documentId)
            ?? throw new BillingException("Document not found.", 404);
        if (!IsPrepayment(document.Type) || !BillingDocumentState.IsIssuedFamily(document.State))
            throw new BillingException("Prepayment payments can only be recorded against an issued prepayment invoice.", 409);

        var propertyId = document.PropertyId ?? "hotel";
        var gate = IssueGate(propertyId);
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync(propertyId, () => RecordPrepaymentPaymentLockedAsync(documentId, request));
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<BillingPrepaymentPaymentDto> RecordPrepaymentPaymentLockedAsync(string documentId, BillingPrepaymentPaymentRequest request)
    {
        var document = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, documentId)
            ?? throw new BillingException("Document not found.", 404);

        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (!string.IsNullOrWhiteSpace(key))
        {
            foreach (var existingId in (await _store.GetIndexAsync(PrepaymentPaymentCollection)).Values.Distinct(StringComparer.Ordinal))
            {
                var existing = await _store.GetAsync<BillingPrepaymentPaymentStorage>(PrepaymentPaymentCollection, existingId);
                if (existing is not null
                    && string.Equals(existing.DocumentId, documentId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.IdempotencyKey, key, StringComparison.Ordinal))
                    return ToPrepaymentPaymentDto(existingId, existing);
            }
        }

        var currency = document.Currency ?? "EUR";
        var amount = BillingMoney.Round(request.Amount, currency);
        var remainingPayable = BillingMoney.Round(document.GrossTotal - document.CreditedAmount - document.PaidAmount, currency);
        if (amount - remainingPayable > 0.009m)
            throw new BillingException("Payment amount exceeds the unpaid balance of the prepayment invoice.", 409);

        var debtor = await ResolveDebtorAsync(document);
        var stored = new BillingPrepaymentPaymentStorage
        {
            DocumentId = documentId,
            BookingId = document.BookingId,
            Year = document.Year,
            FolioId = document.FolioId,
            DebtorId = debtor?.Id,
            Amount = amount,
            Method = string.IsNullOrWhiteSpace(request.Method) ? "transfer" : request.Method.Trim(),
            Reference = request.Reference,
            PostedUtc = _clock.UtcNow,
            IdempotencyKey = key,
            CreatedBy = First(request.CreatedBy, RequestActor.KnownName(_http?.HttpContext), "billing")
        };

        var paymentId = await _store.CreateAsync(PrepaymentPaymentCollection, "ppay-" + Guid.NewGuid().ToString("N"), stored);
        var chart = await _charts.CurrentAsync();

        if (debtor is not null)
        {
            // Debtor prepayment: AR 1210 was debited and GuestDeposits 2400 was credited on issue.
            // Payment clears AR 1210 and allocates against the open item.
            await _posting.PostBalancedAsync(
                stored.PostedUtc,
                "prepayment_payment",
                "Prepayment payment " + (document.Number ?? documentId),
                amount,
                chart.Cash,
                "asset",
                chart.AccountsReceivable,
                "asset",
                bookingId: document.BookingId,
                payerName: document.Payer?.Name,
                sourceType: "billing-prepayment-payment",
                sourceId: paymentId,
                createdBy: stored.CreatedBy,
                method: stored.Method,
                reference: stored.Reference,
                debtorId: debtor.Value.Id);

            var itemId = OpenItemId(documentId);
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId);
            if (item is not null && item.OpenAmount > 0)
            {
                var apply = Math.Min(item.OpenAmount, amount);
                item.OpenAmount = BillingMoney.Round(item.OpenAmount - apply, currency);
                if (item.OpenAmount < 0) item.OpenAmount = 0;
                item.Allocations.Add(new BillingAllocationStorage
                {
                    InvoiceId = documentId,
                    PaymentId = paymentId,
                    Amount = apply,
                    AllocatedUtc = stored.PostedUtc
                });
                await _store.UpdateAsync(OpenItemCollection, itemId, item);
            }
        }
        else
        {
            // Guest prepayment: post cash received to GuestDeposits liability (2400).
            await _posting.PostBalancedAsync(
                stored.PostedUtc,
                "prepayment_payment",
                "Prepayment payment " + (document.Number ?? documentId),
                amount,
                chart.Cash,
                "asset",
                chart.GuestDeposits,
                "liability",
                bookingId: document.BookingId,
                payerName: document.Payer?.Name,
                sourceType: "billing-prepayment-payment",
                sourceId: paymentId,
                createdBy: stored.CreatedBy,
                method: stored.Method,
                reference: stored.Reference);
        }

        document.PaidAmount = BillingMoney.Round(document.PaidAmount + amount, currency);
        await _store.UpdateAsync(DocumentCollection, documentId, document);
        await RederiveOpenItemAsync(documentId);
        return ToPrepaymentPaymentDto(paymentId, stored);
    }

    internal async Task ApplyPrepaymentDeductionsAsync(BillingDocumentStorage document)
    {
        if (!IsInvoiceOrFinal(document.Type))
            return;

        // Remove any prior draft deduction lines before recalculating cleanly
        document.Lines.RemoveAll(line => string.Equals(line.ChargeKind, LedgerChargeKind.PrepaymentDeduction, StringComparison.OrdinalIgnoreCase));
        document.PrepaymentDeductions.Clear();

        var currency = document.Currency ?? "EUR";
        var baseCurrency = document.BaseCurrency ?? currency;
        var rate = document.ExchangeRate > 0 ? document.ExchangeRate : 1m;
        var chargeableGross = BillingMoney.Round(document.Lines.Sum(l => l.Gross), currency);
        if (chargeableGross <= 0)
            return;

        var candidates = await OpenPrepaymentInvoicesForAsync(document);
        if (candidates.Count == 0)
            return;

        var remainingCap = chargeableGross;
        foreach (var (prepayId, prepay, snapshot) in candidates)
        {
            if (remainingCap <= 0)
                break;

            var undeducted = BillingMoney.Round(snapshot.GrossTotal - prepay.CreditedAmount - prepay.DeductedAmount, currency);
            if (undeducted <= 0)
                continue;

            var deductGross = Math.Min(undeducted, remainingCap);
            var ratio = snapshot.GrossTotal > 0 ? deductGross / snapshot.GrossTotal : 0m;
            var sourceLines = snapshot.Lines.Count > 0 ? snapshot.Lines : prepay.Lines;

            decimal allocatedGross = 0m;
            for (var i = 0; i < sourceLines.Count; i++)
            {
                var src = sourceLines[i];
                if (src.Gross <= 0) continue;

                decimal lineGross;
                decimal lineTax;
                decimal lineNet;
                if (Math.Abs(ratio - 1m) < 0.0001m)
                {
                    lineGross = src.Gross;
                    lineTax = src.Tax;
                    lineNet = src.Net;
                }
                else
                {
                    lineGross = i == sourceLines.Count - 1
                        ? BillingMoney.Round(deductGross - allocatedGross, currency)
                        : BillingMoney.Round(src.Gross * ratio, currency);
                    lineTax = src.Gross > 0
                        ? BillingMoney.Round(src.Tax * (lineGross / src.Gross), currency)
                        : 0m;
                    lineNet = BillingMoney.Round(lineGross - lineTax, currency);
                }
                allocatedGross = BillingMoney.Round(allocatedGross + lineGross, currency);

                document.Lines.Add(new BillingLineStorage
                {
                    Description = "Less prepayment " + (snapshot.Number ?? prepayId),
                    Quantity = 1,
                    UnitAmount = -lineNet,
                    Net = -lineNet,
                    Tax = -lineTax,
                    Gross = -lineGross,
                    TaxCategory = src.TaxCategory,
                    TaxRate = src.TaxRate,
                    ExemptionReason = src.ExemptionReason,
                    CityTax = false,
                    BaseNet = -BillingMoney.ToBase(lineNet, rate, baseCurrency),
                    BaseTax = -BillingMoney.ToBase(lineTax, rate, baseCurrency),
                    BaseGross = -BillingMoney.ToBase(lineGross, rate, baseCurrency),
                    ChargeKind = LedgerChargeKind.PrepaymentDeduction,
                    ChargeId = prepayId
                });

                document.PrepaymentDeductions.Add(new BillingPrepaymentDeductionStorage
                {
                    PrepaymentDocumentId = prepayId,
                    PrepaymentNumber = snapshot.Number,
                    Net = lineNet,
                    Tax = lineTax,
                    Gross = lineGross,
                    TaxRate = src.TaxRate,
                    TaxCategory = src.TaxCategory
                });
            }

            remainingCap = BillingMoney.Round(remainingCap - deductGross, currency);
        }

        if (document.PrepaymentDeductions.Count > 0)
            BillingTax.StampTotals(document);
    }

    internal async Task CommitPrepaymentDeductionsAsync(string finalDocId, BillingDocumentStorage document)
    {
        if (document.PrepaymentDeductions.Count == 0)
            return;

        var chart = await _charts.CurrentAsync();
        var currency = document.Currency ?? "EUR";
        var when = document.IssuedUtc ?? _clock.UtcNow;

        foreach (var group in document.PrepaymentDeductions
            .Where(d => !string.IsNullOrWhiteSpace(d.PrepaymentDocumentId) && d.Gross > 0)
            .GroupBy(d => d.PrepaymentDocumentId!, StringComparer.OrdinalIgnoreCase))
        {
            var prepayId = group.Key;
            var deducted = BillingMoney.Round(group.Sum(d => d.Gross), currency);
            var prepay = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, prepayId);
            if (prepay is null)
                continue;

            var maxAvailable = BillingMoney.Round(prepay.GrossTotal - prepay.CreditedAmount - prepay.DeductedAmount, currency);
            if (deducted - maxAvailable > 0.009m)
                throw new BillingException("Prepayment deduction exceeds remaining undeducted prepayment balance.", 409);

            prepay.DeductedAmount = BillingMoney.Round(prepay.DeductedAmount + deducted, currency);
            await _store.UpdateAsync(DocumentCollection, prepayId, prepay);

            // Reclassify held deposit from GuestDeposits (2400) to GuestLedger (1200)
            var isDebtorPrepay = await IsDebtorDocumentAsync(prepay);
            var depositAvailable = isDebtorPrepay
                ? deducted
                : Math.Min(deducted, prepay.PaidAmount);

            if (depositAvailable > 0)
            {
                await _posting.PostBalancedAsync(
                    when,
                    "prepayment_settlement",
                    "Settle prepayment " + (prepay.Number ?? prepayId) + " on " + (document.Number ?? finalDocId),
                    depositAvailable,
                    chart.GuestDeposits,
                    "liability",
                    chart.GuestLedger,
                    "asset",
                    bookingId: document.BookingId,
                    payerName: document.Payer?.Name,
                    sourceType: "billing-prepayment-settlement",
                    sourceId: finalDocId + ":" + prepayId,
                    createdBy: document.IssuedBy,
                    printedInvoiceNumber: document.Number);
            }
        }
    }

    public async Task<List<BillingDocumentDto>> RefundPrepaymentsForCancellationAsync(string bookingId, int year, decimal penalty, string? actor, string? reason)
    {
        var credits = new List<BillingDocumentDto>();
        var prepayments = new List<(string Id, BillingDocumentStorage Doc)>();

        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var doc = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (doc is null || !IsPrepayment(doc.Type) || !BillingDocumentState.IsIssuedFamily(doc.State))
                continue;
            if (!string.Equals(doc.BookingId, bookingId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (year > 0 && doc.Year != year)
                continue;
            prepayments.Add((id, doc));
        }

        if (prepayments.Count == 0)
            return credits;

        var retainRemaining = Math.Max(0m, penalty);
        foreach (var (prepayId, prepay) in prepayments.OrderBy(p => p.Doc.IssuedUtc))
        {
            var currency = prepay.Currency ?? "EUR";
            var openPrepay = BillingMoney.Round(prepay.GrossTotal - prepay.CreditedAmount - prepay.DeductedAmount, currency);
            if (openPrepay <= 0)
                continue;

            var retainedHere = Math.Min(openPrepay, retainRemaining);
            retainRemaining = BillingMoney.Round(retainRemaining - retainedHere, currency);
            var refundable = BillingMoney.Round(openPrepay - retainedHere, currency);
            if (refundable <= 0)
                continue;

            var isFull = refundable + 0.009m >= (prepay.GrossTotal - prepay.CreditedAmount);
            var draft = await CreateCreditNoteAsync(prepayId, new BillingCreditRequest(
                Full: isFull,
                Amount: isFull ? null : refundable,
                Reason: reason ?? "Cancellation refund"));
            var issued = await IssueAsync(draft.Id!, new BillingIssueRequest(draft.Id, actor));
            credits.Add(issued);
        }

        return credits;
    }

    private async Task<List<(string Id, BillingDocumentStorage Doc, BillingIssuedSnapshotStorage Snapshot)>> OpenPrepaymentInvoicesForAsync(BillingDocumentStorage finalDoc)
    {
        var results = new List<(string, BillingDocumentStorage, BillingIssuedSnapshotStorage)>();
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var doc = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (doc is null || !IsPrepayment(doc.Type) || !BillingDocumentState.IsIssuedFamily(doc.State))
                continue;

            var matches = (!string.IsNullOrWhiteSpace(finalDoc.FolioId) && string.Equals(doc.FolioId, finalDoc.FolioId, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(finalDoc.GroupKey) && string.Equals(doc.GroupKey, finalDoc.GroupKey, StringComparison.OrdinalIgnoreCase))
                || (string.IsNullOrWhiteSpace(finalDoc.FolioId) && string.Equals(doc.BookingId, finalDoc.BookingId, StringComparison.OrdinalIgnoreCase));
            if (!matches)
                continue;

            var snapshot = await GetIssuedSnapshotAsync(id);
            if (snapshot is null)
                continue;

            var remaining = snapshot.GrossTotal - doc.CreditedAmount - doc.DeductedAmount;
            if (remaining > 0.009m)
                results.Add((id, doc, snapshot));
        }

        return results.OrderBy(r => r.Item2.IssuedUtc).ToList();
    }

    private static bool ResolveVatOnPrepayments(SystemConfiguration config, string propertyId)
    {
        if (config.Settings is not null
            && config.Settings.TryGetValue("VatOnPrepayments:" + propertyId, out var raw)
            && bool.TryParse(raw, out var propVal))
            return propVal;
        return config.VatOnPrepayments ?? true;
    }

    private async Task PostPrepaymentIssueAsync(string documentId, BillingDocumentStorage document, DateTime when)
    {
        var chart = await _charts.CurrentAsync();
        if (await IsDebtorDocumentAsync(document))
        {
            var debtor = await ResolveDebtorAsync(document);
            await _posting.PostBalancedAsync(
                when,
                "billing_prepayment_invoice",
                "Prepayment invoice " + document.Number,
                document.GrossTotal,
                chart.AccountsReceivable,
                "asset",
                chart.GuestDeposits,
                "liability",
                bookingId: document.BookingId,
                payerName: document.Payer?.Name,
                sourceType: "billing-document",
                sourceId: documentId,
                createdBy: document.IssuedBy,
                printedInvoiceNumber: document.Number,
                debtorId: debtor?.Id);
            return;
        }

        await PostInvoiceStampAsync(documentId, document, when);
    }

    private async Task PostPrepaymentCreditAsync(string creditId, BillingDocumentStorage credit, BillingDocumentStorage relatedPrepay, DateTime when)
    {
        var chart = await _charts.CurrentAsync();
        var currency = credit.Currency ?? "EUR";
        var debtor = await ResolveDebtorAsync(relatedPrepay);
        var amount = credit.GrossTotal;

        if (debtor is not null)
        {
            var itemId = OpenItemId(credit.RelatedDocumentId!);
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId);
            var unpaidPortion = item is not null ? Math.Min(item.OpenAmount, amount) : 0m;
            var paidPortion = BillingMoney.Round(amount - unpaidPortion, currency);

            if (unpaidPortion > 0)
            {
                await _posting.PostBalancedAsync(
                    when,
                    "billing_prepayment_credit",
                    "Prepayment credit note " + credit.Number,
                    unpaidPortion,
                    chart.GuestDeposits,
                    "liability",
                    chart.AccountsReceivable,
                    "asset",
                    bookingId: credit.BookingId,
                    payerName: credit.Payer?.Name,
                    sourceType: "billing-document",
                    sourceId: creditId + ":ar",
                    createdBy: credit.IssuedBy,
                    printedInvoiceNumber: credit.Number,
                    debtorId: debtor.Value.Id);
            }

            if (paidPortion > 0)
            {
                await _posting.PostBalancedAsync(
                    when,
                    "billing_prepayment_refund",
                    "Prepayment refund " + credit.Number,
                    paidPortion,
                    chart.GuestDeposits,
                    "liability",
                    chart.Cash,
                    "asset",
                    bookingId: credit.BookingId,
                    payerName: credit.Payer?.Name,
                    sourceType: "billing-document",
                    sourceId: creditId + ":cash",
                    createdBy: credit.IssuedBy,
                    printedInvoiceNumber: credit.Number,
                    debtorId: debtor.Value.Id);
            }
            return;
        }

        // Guest prepayment credit: refund from GuestDeposits if paid, else stamp
        var refundableDeposit = Math.Min(amount, relatedPrepay.PaidAmount);
        if (refundableDeposit > 0)
        {
            await _posting.PostBalancedAsync(
                when,
                "billing_prepayment_refund",
                "Prepayment refund " + credit.Number,
                refundableDeposit,
                chart.GuestDeposits,
                "liability",
                chart.Cash,
                "asset",
                bookingId: credit.BookingId,
                payerName: credit.Payer?.Name,
                sourceType: "billing-document",
                sourceId: creditId,
                createdBy: credit.IssuedBy,
                printedInvoiceNumber: credit.Number);
        }
        else
        {
            await PostInvoiceStampAsync(creditId, credit, when);
        }
    }

    private static BillingPrepaymentPaymentDto ToPrepaymentPaymentDto(string id, BillingPrepaymentPaymentStorage stored)
        => new(id, stored.DocumentId, stored.BookingId, stored.Amount, stored.Method, stored.Reference, stored.PostedUtc, stored.IdempotencyKey);
}
