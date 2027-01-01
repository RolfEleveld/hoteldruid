using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    /// <summary>Allocation payment ids for money received on a booking start with this prefix, followed by the booking id.</summary>
    internal const string BookingMoneyPrefix = "booking:";

    // ─── Live path: each money event allocates itself to the open items it settles ───

    /// <summary>
    /// Records money received on (or refunded from) a booking against the issued invoices that bill that booking's charges.
    /// The booking's charges name the invoices (per-charge allocations), so a payment on any member of a group invoice
    /// settles that group invoice. Called in the same request that posts the money.
    /// </summary>
    public async Task AllocateBookingMoneyAsync(string bookingId)
    {
        var gate = IssueGate("open-items");
        await gate.WaitAsync();
        try
        {
            await RunUnitAsync("hotel", async () =>
            {
                await AllocateBookingMoneyCoreAsync(bookingId);
                return 0;
            });
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Posts a booking payment, deposit or refund and allocates it to the open items of the invoices that bill the
    /// booking's charges, in one staged unit: either both the journal and the allocation are stored, or neither.
    /// </summary>
    public async Task<LedgerEntry> PostBookingTransactionAsync(
        string bookingId,
        DateTime when,
        string? type,
        decimal amount,
        string? description,
        string appliedTo,
        bool isDeposit,
        bool isRefund,
        string? createdBy,
        string? method,
        string? reference,
        string sourceId)
    {
        var gate = IssueGate("open-items");
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync("hotel", async () =>
            {
                var chart = await _charts.CurrentAsync();
                LedgerEntry created;
                if (isRefund)
                    created = await _posting.PostBalancedAsync(when, "booking_refund", description ?? "Booking refund", amount, isDeposit ? chart.GuestDeposits : chart.GuestLedger, isDeposit ? "liability" : "asset", chart.Cash, "asset", bookingId: bookingId, sourceType: "booking-transaction", sourceId: sourceId, createdBy: createdBy, appliedTo: appliedTo, method: method, reference: reference);
                else if (isDeposit)
                    created = await _posting.PostBalancedAsync(when, "booking_deposit", description ?? "Booking deposit", amount, chart.Cash, "asset", chart.GuestDeposits, "liability", bookingId: bookingId, sourceType: "booking-transaction", sourceId: sourceId, createdBy: createdBy, appliedTo: appliedTo, method: method, reference: reference);
                else
                    created = await _posting.PostBalancedAsync(when, "booking_payment", description ?? "Booking payment", amount, chart.Cash, "asset", chart.GuestLedger, "asset", bookingId: bookingId, sourceType: "booking-transaction", sourceId: sourceId, createdBy: createdBy, appliedTo: appliedTo, method: method, reference: reference);
                _ = type;
                await AllocateBookingMoneyCoreAsync(bookingId);
                return created;
            });
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task AllocateBookingMoneyCoreAsync(string bookingId)
    {
        var model = await BuildSettlementModelAsync(bookingId);
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await ReallocateBookingAsync(model, bookingId, touched);
        foreach (var id in touched)
            await WriteSettlementAsync(model, model.Targets[id]);
    }

    /// <summary>Creates the open item of a newly issued document and settles it with money already received on its bookings.</summary>
    internal async Task SettleIssuedDocumentAsync(string documentId)
    {
        var model = await BuildSettlementModelAsync(scopeDocumentId: documentId);
        if (!model.Targets.TryGetValue(documentId, out var target))
            return;
        await EnsureOpenItemAsync(model, target);
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { documentId };
        if (!target.Prepayment)
        {
            foreach (var bookingId in target.CoveredBookings.OrderBy(b => b, StringComparer.Ordinal))
                await ReallocateBookingAsync(model, bookingId, touched);
        }
        foreach (var id in touched)
            await WriteSettlementAsync(model, model.Targets[id]);
    }

    /// <summary>Re-derives the open amount of one document's open item from its stored allocations and credits.</summary>
    internal async Task RederiveOpenItemAsync(string documentId)
    {
        var model = await BuildSettlementModelAsync(scopeDocumentId: documentId);
        if (model.Targets.TryGetValue(documentId, out var target))
            await WriteSettlementAsync(model, target);
    }

    // ─── Repair path: data maintenance recomputes every open item from allocations ───

    /// <summary>
    /// Repair for stored data. Recomputes every open item from the issued documents, credits, debtor-payment
    /// allocations, prepayment payments and booking money. Idempotent: a second run writes nothing.
    /// </summary>
    public async Task<int> RepairOpenItemsAsync()
    {
        var gate = IssueGate("open-items");
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync("hotel", async () =>
            {
                var model = await BuildSettlementModelAsync();
                var changed = 0;
                foreach (var target in model.Targets.Values)
                    if (await EnsureOpenItemAsync(model, target))
                        changed++;

                // Booking money allocations are rebuilt; debtor-payment and prepayment allocations stay as recorded.
                foreach (var target in model.Targets.Values)
                    target.BookingAllocations.Clear();
                var bookings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var target in model.Targets.Values.Where(t => !t.Prepayment))
                    bookings.UnionWith(target.CoveredBookings);
                var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var bookingId in bookings.OrderBy(b => b, StringComparer.Ordinal))
                {
                    await ReallocateBookingAsync(model, bookingId, touched);
                }

                foreach (var target in model.Targets.Values.OrderBy(t => t.Id, StringComparer.Ordinal))
                    if (await WriteSettlementAsync(model, target))
                        changed++;

                // Open items whose invoice no longer exists are left alone.
                return changed;
            });
        }
        finally
        {
            gate.Release();
        }
    }

    // ─── Model ───

    private sealed class SettlementTarget
    {
        public string Id = "";
        public BillingDocumentStorage Doc = null!;
        public decimal Gross;
        public bool Debtor;
        public bool Prepayment;
        public DateTime IssuedUtc;
        public List<(string CreditId, decimal Amount, DateTime When)> Credits = [];
        public List<BillingAllocationStorage> RecordedPayments = [];
        public List<BillingAllocationStorage> BookingAllocations = [];
        public HashSet<string> CoveredBookings = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, decimal> ShareByBooking = new(StringComparer.OrdinalIgnoreCase);
        public BillingOpenItemStorage? Item;
        public string ItemId = "";

        public decimal CreditedTotal => Credits.Sum(c => c.Amount);
        /// <summary>Amount the document asks for: gross, or for a debtor invoice gross minus the prepaid amount already received.</summary>
        public decimal Due;
        public decimal Capacity(string currency) => Math.Max(0m, BillingMoney.Round(Due - CreditedTotal, currency));
        public decimal Paid => RecordedPayments.Sum(a => a.Amount) + BookingAllocations.Sum(a => a.Amount);
    }

    private sealed class SettlementModel
    {
        public Dictionary<string, SettlementTarget> Targets = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, BillingChargeStorage> Charges = new(StringComparer.Ordinal);
        public Dictionary<string, List<LedgerEntry>> LedgerByBooking = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> RoomFolioByBooking = new(StringComparer.OrdinalIgnoreCase);
        public AccountChart Chart = null!;
    }

    private async Task<Dictionary<string, T>> ReadAllAsync<T>(string collection) where T : class
    {
        var rows = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var id in (await _store.GetIndexAsync(collection)).Values.Distinct(StringComparer.Ordinal))
        {
            var row = await _store.GetAsync<T>(collection, id);
            if (row is not null)
                rows[id] = row;
        }
        return rows;
    }

    private static bool IsBookingMoney(BillingAllocationStorage allocation)
        => allocation.PaymentId?.StartsWith(BookingMoneyPrefix, StringComparison.OrdinalIgnoreCase) == true;

    private static string BookingOf(BillingAllocationStorage allocation)
        => allocation.PaymentId![BookingMoneyPrefix.Length..];

    /// <summary>
    /// Loads the settlement model. With a scope (one booking whose money changed, or one document being issued),
    /// only the invoices that bill that booking's charges, their credit notes and those bookings' ledgers are read,
    /// so a payment never sweeps the whole hotel. Repair passes no scope and reads everything.
    /// </summary>
    private async Task<SettlementModel> BuildSettlementModelAsync(string? scopeBookingId = null, string? scopeDocumentId = null)
    {
        var model = new SettlementModel { Chart = await _charts.CurrentAsync() };
        var documents = await ReadAllAsync<BillingDocumentStorage>(DocumentCollection);
        model.Charges = await ReadAllAsync<BillingChargeStorage>(ChargeCollection);

        HashSet<string>? scopeDocs = null;
        HashSet<string>? scopeBookings = null;
        if (scopeBookingId is not null || scopeDocumentId is not null)
        {
            scopeDocs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            scopeBookings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (scopeBookingId is not null)
                scopeBookings.Add(scopeBookingId);
            if (scopeDocumentId is not null && documents.TryGetValue(scopeDocumentId, out var scoped))
            {
                scopeDocs.Add(scopeDocumentId);
                if (!string.IsNullOrWhiteSpace(scoped.BookingId))
                    scopeBookings.Add(scoped.BookingId);
                foreach (var bid in scoped.BookingIds ?? [])
                    scopeBookings.Add(bid);
            }
            bool grew;
            do
            {
                grew = false;
                foreach (var charge in model.Charges.Values)
                {
                    if (string.IsNullOrWhiteSpace(charge.BookingId))
                        continue;
                    var docIds = (charge.Allocations ?? []).Where(a => !a.Reopened && !string.IsNullOrWhiteSpace(a.DocumentId)).Select(a => a.DocumentId!).ToList();
                    if ((charge.Allocations ?? []).Count == 0 && !string.IsNullOrWhiteSpace(charge.InvoicedDocumentId))
                        docIds.Add(charge.InvoicedDocumentId);
                    if (scopeBookings.Contains(charge.BookingId))
                        foreach (var d in docIds)
                            if (scopeDocs.Add(d))
                                grew = true;
                    if (docIds.Any(scopeDocs.Contains) && scopeBookings.Add(charge.BookingId))
                        grew = true;
                }
                foreach (var (id, doc) in documents)
                {
                    var members = new List<string>();
                    if (!string.IsNullOrWhiteSpace(doc.BookingId))
                        members.Add(doc.BookingId);
                    members.AddRange(doc.BookingIds ?? []);
                    if (scopeDocs.Contains(id))
                        foreach (var m in members)
                            if (scopeBookings.Add(m))
                                grew = true;
                    if (!IsPrepayment(doc.Type) && members.Any(scopeBookings.Contains) && scopeDocs.Add(id))
                        grew = true;
                }
            } while (grew);

            documents = documents
                .Where(kv => scopeDocs.Contains(kv.Key)
                    || (!string.IsNullOrWhiteSpace(kv.Value.RelatedDocumentId) && scopeDocs.Contains(kv.Value.RelatedDocumentId)))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }

        var openItems = new Dictionary<string, BillingOpenItemStorage>(StringComparer.Ordinal);
        foreach (var id in documents.Keys)
        {
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, OpenItemId(id));
            if (item is not null)
                openItems[OpenItemId(id)] = item;
        }
        // Recorded payments always come from their own records (debtor payments, prepayment payments),
        // never from the open item, so a payment that did not write an allocation is still counted.
        var debtorPayments = await ReadAllAsync<BillingDebtorPaymentStorage>(DebtorPaymentCollection);
        var prepayPayments = await ReadAllAsync<BillingPrepaymentPaymentStorage>(PrepaymentPaymentCollection);

        foreach (var (id, doc) in documents)
        {
            if (!BillingDocumentState.IsIssuedFamily(doc.State))
                continue;
            if (!IsInvoiceOrFinal(doc.Type) && !IsPrepayment(doc.Type))
                continue;
            var snapshot = await _store.GetAsync<BillingIssuedSnapshotStorage>(IssuedCollection, id);
            var target = new SettlementTarget
            {
                Id = id,
                Doc = doc,
                Gross = snapshot?.GrossTotal ?? doc.GrossTotal,
                Due = snapshot?.GrossTotal ?? doc.GrossTotal,
                Debtor = await IsDebtorDocumentAsync(doc),
                Prepayment = IsPrepayment(doc.Type),
                IssuedUtc = doc.IssuedUtc ?? snapshot?.IssuedUtc ?? doc.CreatedUtc,
                ItemId = OpenItemId(id)
            };
            if (target.Debtor)
                target.Due = DebtorDue(doc);
            target.Item = openItems.GetValueOrDefault(target.ItemId);
            if (!string.IsNullOrWhiteSpace(doc.BookingId))
                target.CoveredBookings.Add(doc.BookingId);
            foreach (var bid in doc.BookingIds ?? [])
                if (!string.IsNullOrWhiteSpace(bid))
                    target.CoveredBookings.Add(bid);
            if (target.Item is not null)
                target.BookingAllocations = target.Item.Allocations.Where(IsBookingMoney).Select(Clone).ToList();
            model.Targets[id] = target;
        }

        foreach (var (creditId, credit) in documents)
        {
            if (!string.Equals(credit.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                || !BillingDocumentState.IsIssuedFamily(credit.State)
                || string.IsNullOrWhiteSpace(credit.RelatedDocumentId))
                continue;
            if (model.Targets.TryGetValue(credit.RelatedDocumentId, out var target))
                target.Credits.Add((creditId, credit.GrossTotal, credit.IssuedUtc ?? credit.CreatedUtc));
        }
        foreach (var target in model.Targets.Values)
            target.Credits = target.Credits.OrderBy(c => c.CreditId, StringComparer.Ordinal).ToList();

        // Charges are the single source of which invoice bills which booking.
        foreach (var charge in model.Charges.Values)
        {
            if (string.IsNullOrWhiteSpace(charge.BookingId))
                continue;
            var allocations = charge.Allocations ?? [];
            if (allocations.Count == 0 && !string.IsNullOrWhiteSpace(charge.InvoicedDocumentId)
                && model.Targets.TryGetValue(charge.InvoicedDocumentId, out var legacy) && !legacy.Prepayment)
            {
                legacy.CoveredBookings.Add(charge.BookingId);
                legacy.ShareByBooking[charge.BookingId] = legacy.ShareByBooking.GetValueOrDefault(charge.BookingId) + charge.Gross;
            }
            foreach (var allocation in allocations.Where(a => !a.Reopened && !string.IsNullOrWhiteSpace(a.DocumentId)))
            {
                if (!model.Targets.TryGetValue(allocation.DocumentId!, out var target) || target.Prepayment)
                    continue;
                target.CoveredBookings.Add(charge.BookingId);
                var held = Math.Max(0m, allocation.InvoicedGross - allocation.CreditedGross);
                target.ShareByBooking[charge.BookingId] = target.ShareByBooking.GetValueOrDefault(charge.BookingId) + held;
            }

            if (!string.IsNullOrWhiteSpace(charge.FolioId) && charge.Gross > 0
                && !model.RoomFolioByBooking.ContainsKey(charge.BookingId)
                && (string.Equals(charge.ChargeKind, LedgerChargeKind.Stay, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(charge.ChargeKind, LedgerChargeKind.Adjustment, StringComparison.OrdinalIgnoreCase)))
                model.RoomFolioByBooking[charge.BookingId] = charge.FolioId;
        }

        // Recorded payments: debtor-payment allocations and prepayment-invoice payments.
        foreach (var (paymentId, payment) in debtorPayments.OrderBy(kv => kv.Value.PostedUtc).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (var allocation in payment.Allocations)
            {
                if (string.IsNullOrWhiteSpace(allocation.InvoiceId) || !model.Targets.TryGetValue(allocation.InvoiceId, out var target))
                    continue;
                target.RecordedPayments.Add(new BillingAllocationStorage
                {
                    InvoiceId = target.Id,
                    PaymentId = allocation.PaymentId ?? paymentId,
                    Amount = allocation.Amount,
                    AllocatedUtc = allocation.AllocatedUtc
                });
            }
        }
        foreach (var (paymentId, payment) in prepayPayments.OrderBy(kv => kv.Value.PostedUtc).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(payment.DocumentId) || !model.Targets.TryGetValue(payment.DocumentId, out var target) || !target.Prepayment)
                continue;
            target.RecordedPayments.Add(new BillingAllocationStorage
            {
                InvoiceId = target.Id,
                PaymentId = paymentId,
                Amount = payment.Amount,
                AllocatedUtc = payment.PostedUtc
            });
        }

        List<LedgerEntry> ledgerLines;
        if (scopeBookings is null)
            ledgerLines = await _ledger.ReadAllAsync();
        else
        {
            ledgerLines = [];
            foreach (var bid in scopeBookings)
                ledgerLines.AddRange(await _ledger.GetEntriesForBookingAsync(bid, DateTime.MinValue, DateTime.MaxValue));
        }
        foreach (var line in ledgerLines)
        {
            if (string.IsNullOrWhiteSpace(line.BookingId))
                continue;
            if (!model.LedgerByBooking.TryGetValue(line.BookingId, out var list))
                model.LedgerByBooking[line.BookingId] = list = [];
            list.Add(line);
        }

        return model;
    }

    private static BillingAllocationStorage Clone(BillingAllocationStorage a) => new()
    {
        InvoiceId = a.InvoiceId,
        PaymentId = a.PaymentId,
        CreditNoteId = a.CreditNoteId,
        Amount = a.Amount,
        AllocatedUtc = a.AllocatedUtc
    };

    /// <summary>Money received on a booking: payments, held or applied deposits and prepaid amounts, minus refunds.</summary>
    private async Task<decimal> BookingFundsAsync(SettlementModel model, string bookingId)
    {
        var lines = model.LedgerByBooking.GetValueOrDefault(bookingId) ?? [];
        var relevant = lines
            .Where(line => !string.Equals(line.SourceType, "billing-prepayment-payment", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.SourceType, "billing-prepayment-settlement", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.EntryType, "billing_prepayment_invoice", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.EntryType, "billing_prepayment_credit", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.EntryType, "billing_prepayment_refund", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var totals = BookingLedgerTotals.From(relevant, model.Chart);
        var postedPrepaid = relevant
            .Where(line => string.Equals(line.EntryType, "booking_prepaid", StringComparison.OrdinalIgnoreCase) && line.AccountCode == model.Chart.GuestDeposits)
            .Sum(line => line.Credit - line.Debit);
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        var fieldPrepaid = booking?.PrepaidAmount is > 0 ? (decimal)booking.PrepaidAmount.Value : 0m;
        var unpostedPrepaid = fieldPrepaid > postedPrepaid ? fieldPrepaid - postedPrepaid : 0m;
        // Older and seeded journals name a booking payment "payment" instead of "booking_payment".
        var legacyPayments = relevant
            .Where(line => string.Equals(line.EntryType, "payment", StringComparison.OrdinalIgnoreCase) && line.AccountCode == model.Chart.GuestLedger)
            .Sum(line => line.Credit - line.Debit);
        // A room move carries a payment to the continued booking: the debit on the guest ledger leaves this booking.
        var carriedOut = relevant
            .Where(line => string.Equals(line.EntryType, "booking_payment", StringComparison.OrdinalIgnoreCase) && line.AccountCode == model.Chart.GuestLedger)
            .Sum(line => line.Debit);
        // Checkout or a move applies a held deposit to the guest ledger; the money stays received.
        var depositsApplied = relevant
            .Where(line => string.Equals(line.EntryType, "booking_deposit_application", StringComparison.OrdinalIgnoreCase) && line.AccountCode == model.Chart.GuestLedger)
            .Sum(line => line.Credit - line.Debit);
        var funds = totals.PaymentsTotal - totals.RefundsTotal + totals.DepositsHeld + unpostedPrepaid + legacyPayments - carriedOut + depositsApplied;
        return funds < 0 ? 0 : funds;
    }

    /// <summary>
    /// Allocates one booking's received money once: its own share on each invoice billing its charges, room-charge
    /// folio first; then anything left settles the rest of those invoices (a group member paying for the group).
    /// Only this booking's allocations change; other bookings' allocations stay as stored.
    /// </summary>
    private async Task ReallocateBookingAsync(SettlementModel model, string bookingId, HashSet<string> touched)
    {
        var candidates = model.Targets.Values
            .Where(t => !t.Prepayment && !t.Debtor && t.CoveredBookings.Contains(bookingId))
            .ToList();
        foreach (var target in candidates)
        {
            if (target.BookingAllocations.RemoveAll(a => string.Equals(BookingOf(a), bookingId, StringComparison.OrdinalIgnoreCase)) > 0)
                touched.Add(target.Id);
        }
        if (candidates.Count == 0)
            return;

        var funds = await BookingFundsAsync(model, bookingId);
        if (funds <= 0.009m)
            return;

        var roomFolio = model.RoomFolioByBooking.GetValueOrDefault(bookingId);
        var ordered = candidates
            .OrderBy(t => !string.IsNullOrWhiteSpace(roomFolio) && string.Equals(t.Doc.FolioId, roomFolio, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(t => t.IssuedUtc)
            .ThenBy(t => t.Id, StringComparer.Ordinal)
            .ToList();
        var lines = model.LedgerByBooking.GetValueOrDefault(bookingId) ?? [];
        // The allocation is dated by the money itself, so a repair never counts as new activity for retention.
        var moneyDates = lines.Where(IsMoneyLine).Select(l => l.Timestamp).ToList();

        void Give(SettlementTarget target, decimal take)
        {
            var existing = target.BookingAllocations.FirstOrDefault(a => string.Equals(BookingOf(a), bookingId, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                target.BookingAllocations.Add(new BillingAllocationStorage { InvoiceId = target.Id, PaymentId = BookingMoneyPrefix + bookingId, Amount = take, AllocatedUtc = moneyDates.Count > 0 ? moneyDates.Max() : target.IssuedUtc });
            else
                existing.Amount += take;
            touched.Add(target.Id);
            funds -= take;
        }

        foreach (var target in ordered)
        {
            if (funds <= 0.009m)
                break;
            var currency = target.Doc.Currency ?? "EUR";
            var share = target.ShareByBooking.TryGetValue(bookingId, out var s) ? s : target.Capacity(currency);
            var room = Math.Min(share, target.Capacity(currency)) - target.Paid;
            var take = Math.Min(funds, Math.Max(0m, room));
            if (take > 0.009m)
                Give(target, BillingMoney.Round(take, currency));
        }

        foreach (var target in ordered)
        {
            if (funds <= 0.009m)
                break;
            var currency = target.Doc.Currency ?? "EUR";
            var take = Math.Min(funds, Math.Max(0m, target.Capacity(currency) - target.Paid));
            if (take > 0.009m)
                Give(target, BillingMoney.Round(take, currency));
        }
    }

    private static bool IsMoneyLine(LedgerEntry line)
        => string.Equals(line.EntryType, "booking_payment", StringComparison.OrdinalIgnoreCase)
            || string.Equals(line.EntryType, "booking_deposit", StringComparison.OrdinalIgnoreCase)
            || string.Equals(line.EntryType, "booking_prepaid", StringComparison.OrdinalIgnoreCase)
            || string.Equals(line.EntryType, "booking_refund", StringComparison.OrdinalIgnoreCase)
            || string.Equals(line.EntryType, "payment", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> EnsureOpenItemAsync(SettlementModel model, SettlementTarget target)
    {
        if (target.Item is not null)
            return false;
        var debtor = target.Debtor ? await ResolveDebtorAsync(target.Doc) : null;
        if (target.Debtor && debtor is null)
            return false;
        var issued = DateOnly.FromDateTime(target.IssuedUtc);
        var currency = target.Doc.Currency ?? debtor?.Stored.Currency ?? "EUR";
        var item = new BillingOpenItemStorage
        {
            InvoiceId = target.Id,
            DebtorId = debtor?.Id,
            Number = target.Doc.Number,
            IssueDate = issued,
            DueDate = target.Doc.DueDate ?? issued,
            OriginalAmount = target.Debtor ? DebtorDue(target.Doc) : target.Gross,
            OpenAmount = target.Debtor ? DebtorDue(target.Doc) : target.Gross,
            BookingId = target.Doc.BookingId,
            Year = target.Doc.Year,
            PayerId = target.Doc.PayerId,
            PayerName = target.Doc.Payer?.Name ?? debtor?.Stored.Name ?? "Guest",
            PayerKind = target.Doc.Payer?.Kind ?? debtor?.Stored.Kind ?? BillingPartyKind.Guest,
            Currency = currency,
            Language = target.Doc.Payer?.Language ?? debtor?.Stored.Language ?? "en",
            PropertyId = target.Doc.PropertyId ?? "hotel"
        };
        await _store.PutAsync(OpenItemCollection, target.ItemId, item, indexKey: target.ItemId);
        target.Item = item;
        return true;
    }

    /// <summary>Writes open = gross − allocated payments − credits (+ dunning fees and interest while something is open).</summary>
    private async Task<bool> WriteSettlementAsync(SettlementModel model, SettlementTarget target)
    {
        var changed = false;
        var currency = target.Doc.Currency ?? "EUR";
        var paid = BillingMoney.Round(target.Paid, currency);
        if (!target.Prepayment && target.Doc.PaidAmount != paid)
        {
            target.Doc.PaidAmount = paid;
            await _store.UpdateAsync(DocumentCollection, target.Id, target.Doc);
            changed = true;
        }

        var item = target.Item;
        if (item is null)
            return changed;

        var allocations = new List<BillingAllocationStorage>();
        allocations.AddRange(target.RecordedPayments.Select(Clone));
        allocations.AddRange(target.BookingAllocations.OrderBy(a => a.PaymentId, StringComparer.Ordinal).Select(Clone));
        foreach (var credit in target.Credits)
        {
            var prior = item.Allocations.FirstOrDefault(a => string.Equals(a.CreditNoteId, credit.CreditId, StringComparison.OrdinalIgnoreCase));
            allocations.Add(new BillingAllocationStorage
            {
                InvoiceId = target.Id,
                CreditNoteId = credit.CreditId,
                Amount = credit.Amount,
                AllocatedUtc = prior?.AllocatedUtc ?? credit.When
            });
        }

        var baseOpen = Math.Max(0m, BillingMoney.Round(target.Due - target.CreditedTotal - paid, currency));
        var extras = item.DunningHistory.Sum(h => h.FeeAmount + h.InterestAmount);
        var open = baseOpen <= 0 ? 0m : BillingMoney.Round(baseOpen + extras, currency);

        if (item.OpenAmount == open && SameAllocations(item.Allocations, allocations))
            return changed;
        item.OpenAmount = open;
        item.Allocations = allocations;
        await _store.UpdateAsync(OpenItemCollection, target.ItemId, item);
        return true;
    }

    private static bool SameAllocations(List<BillingAllocationStorage> a, List<BillingAllocationStorage> b)
        => a.Count == b.Count && a.Zip(b).All(p =>
            string.Equals(p.First.PaymentId, p.Second.PaymentId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.First.CreditNoteId, p.Second.CreditNoteId, StringComparison.OrdinalIgnoreCase)
            && p.First.Amount == p.Second.Amount);
}
