using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    public const string DebtorCollection = "billing_debtors";
    public const string OpenItemCollection = "billing_open_items";
    public const string DebtorPaymentCollection = "billing_debtor_payments";

    public async Task<List<BillingDebtorDto>> ListDebtorsAsync()
    {
        await EnsureDebtorsForPayersAsync();
        var rows = new List<BillingDebtorDto>();
        foreach (var id in (await _store.GetIndexAsync(DebtorCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, id);
            if (stored is not null)
                rows.Add(await ToDebtorDtoAsync(id, stored));
        }

        return rows.OrderBy(row => row.Name).ToList();
    }

    public async Task<BillingDebtorDto?> GetDebtorAsync(string id)
    {
        var stored = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, id);
        return stored is null ? null : await ToDebtorDtoAsync(id, stored);
    }

    public async Task<BillingDebtorDto> UpdateDebtorAsync(string id, BillingDebtorWriteDto request)
    {
        var stored = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, id)
            ?? throw new BillingException("Debtor not found.", 404);
        if (request.PaymentTermsDays is >= 0)
            stored.PaymentTermsDays = request.PaymentTermsDays.Value;
        await _store.UpdateAsync(DebtorCollection, id, stored);
        return await ToDebtorDtoAsync(id, stored);
    }

    public async Task<List<BillingOpenItemDto>> ListOpenItemsAsync(string debtorId)
    {
        var rows = new List<BillingOpenItemDto>();
        foreach (var id in (await _store.GetIndexAsync(OpenItemCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, id);
            if (stored is null || !string.Equals(stored.DebtorId, debtorId, StringComparison.OrdinalIgnoreCase))
                continue;
            rows.Add(ToOpenItemDto(stored));
        }

        return rows.OrderBy(row => row.DueDate).ThenBy(row => row.Number).ToList();
    }

    public async Task<BillingAgingDto> AgingAsync(string? debtorId = null)
    {
        var asOf = DateOnly.FromDateTime(_clock.UtcNow);
        decimal current = 0, d30 = 0, d60 = 0, d90 = 0;
        foreach (var id in (await _store.GetIndexAsync(OpenItemCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, id);
            if (stored is null || stored.OpenAmount <= 0)
                continue;
            if (!string.IsNullOrWhiteSpace(debtorId) && !string.Equals(stored.DebtorId, debtorId, StringComparison.OrdinalIgnoreCase))
                continue;
            switch (BillingAging.Bucket(stored.DueDate, asOf))
            {
                case "30": d30 += stored.OpenAmount; break;
                case "60": d60 += stored.OpenAmount; break;
                case "90": d90 += stored.OpenAmount; break;
                default: current += stored.OpenAmount; break;
            }
        }

        return new BillingAgingDto(current, d30, d60, d90, current + d30 + d60 + d90);
    }

    public async Task<BillingDebtorPaymentDto> RecordDebtorPaymentAsync(string debtorId, BillingDebtorPaymentRequest request)
    {
        var debtor = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, debtorId)
            ?? throw new BillingException("Debtor not found.", 404);
        if (request.Amount <= 0)
            throw new BillingException("A debtor payment needs an amount greater than zero.");

        var gate = IssueGate("hotel");
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync("hotel", () => RecordDebtorPaymentLockedAsync(debtorId, debtor, request));
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<BillingDebtorPaymentDto> AllocateDebtorPaymentAsync(string paymentId, BillingAllocateRequest request)
    {
        var payment = await _store.GetAsync<BillingDebtorPaymentStorage>(DebtorPaymentCollection, paymentId)
            ?? throw new BillingException("Payment not found.", 404);
        var gate = IssueGate("hotel");
        await gate.WaitAsync();
        try
        {
            payment = await _store.GetAsync<BillingDebtorPaymentStorage>(DebtorPaymentCollection, paymentId) ?? payment;
            if (!string.IsNullOrWhiteSpace(request.IdempotencyKey)
                && string.Equals(payment.IdempotencyKey, request.IdempotencyKey, StringComparison.Ordinal)
                && payment.Allocations.Count > 0
                && request.Allocations is { Count: > 0 }
                && AllocationsMatch(payment.Allocations, request.Allocations))
                return ToPaymentDto(paymentId, payment);

            await ApplyAllocationsAsync(paymentId, payment, request.Allocations ?? []);
            if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
                payment.IdempotencyKey = request.IdempotencyKey;
            await _store.UpdateAsync(DebtorPaymentCollection, paymentId, payment);
            foreach (var allocation in payment.Allocations.Where(a => !string.IsNullOrWhiteSpace(a.InvoiceId)).Select(a => a.InvoiceId!).Distinct(StringComparer.OrdinalIgnoreCase))
                await RederiveOpenItemAsync(allocation);
            return ToPaymentDto(paymentId, payment);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<BillingDebtorDto> StatementAsync(string debtorId)
        => await GetDebtorAsync(debtorId) ?? throw new BillingException("Debtor not found.", 404);

    internal async Task EnsureDebtorForPayerAsync(string? payerId)
    {
        if (string.IsNullOrWhiteSpace(payerId))
            return;
        var payer = await _store.GetAsync<BillingPayerStorage>(PayerCollection, payerId);
        if (payer is null || !BillingDebtorKind.IsDebtor(payer.Kind))
            return;
        if (await FindDebtorByPayerAsync(payerId) is not null)
            return;

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var stored = new BillingDebtorStorage
        {
            PayerId = payerId,
            Kind = payer.Kind,
            Name = payer.Name,
            PaymentTermsDays = config.DefaultPaymentTermsDays is > 0 ? config.DefaultPaymentTermsDays.Value : 14,
            Language = payer.Language,
            Currency = payer.Currency,
            CreatedUtc = _clock.UtcNow
        };
        await _store.PutAsync(DebtorCollection, DebtorStoreId(payerId), stored, indexKey: DebtorStoreId(payerId));
    }

    internal async Task StampDebtorDueDateAsync(BillingDocumentStorage document)
    {
        if (!IsInvoiceOrFinal(document.Type) && !IsPrepayment(document.Type))
            return;
        var debtor = await ResolveDebtorAsync(document);
        if (debtor is null)
            return;
        document.DebtorId = debtor.Value.Id;
        document.PaymentTermsDays = debtor.Value.Stored.PaymentTermsDays;
        var issued = DateOnly.FromDateTime(document.IssuedUtc ?? _clock.UtcNow);
        document.DueDate = issued.AddDays(document.PaymentTermsDays);
    }

    internal async Task ApplyDebtorIssueAsync(string documentId, BillingDocumentStorage document)
    {
        if (!IsInvoiceOrFinal(document.Type) && !IsPrepayment(document.Type))
            return;
        var debtor = await ResolveDebtorAsync(document);
        if (debtor is null)
            return;

        await StampDebtorDueDateAsync(document);
        await _store.UpdateAsync(DocumentCollection, documentId, document);

        var issued = DateOnly.FromDateTime(document.IssuedUtc ?? _clock.UtcNow);
        var due = DebtorDue(document);
        var itemId = OpenItemId(documentId);
        if (!await _store.ExistsAsync(OpenItemCollection, itemId))
        {
            await _store.PutAsync(OpenItemCollection, itemId, new BillingOpenItemStorage
            {
                InvoiceId = documentId,
                DebtorId = document.DebtorId,
                Number = document.Number,
                IssueDate = issued,
                DueDate = document.DueDate ?? issued,
                OriginalAmount = due,
                OpenAmount = due,
                BookingId = document.BookingId,
                Year = document.Year,
                PayerId = document.PayerId,
                PayerName = document.Payer?.Name ?? debtor.Value.Stored.Name,
                PayerKind = document.Payer?.Kind ?? debtor.Value.Stored.Kind,
                Currency = document.Currency ?? debtor.Value.Stored.Currency ?? "EUR",
                Language = document.Payer?.Language ?? debtor.Value.Stored.Language ?? "en",
                PropertyId = document.PropertyId ?? "hotel"
            }, indexKey: itemId);
        }
    }

    internal static decimal DebtorDue(BillingDocumentStorage document)
    {
        var due = document.GrossTotal - document.PrepaidAmount;
        return due < 0 ? 0 : due;
    }

    internal async Task ApplyDebtorCreditAsync(string creditId, BillingDocumentStorage credit)
    {
        if (string.IsNullOrWhiteSpace(credit.RelatedDocumentId))
            return;
        var itemId = OpenItemId(credit.RelatedDocumentId);
        var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId);
        if (item is null)
            return;
        if (item.Allocations.Any(row => string.Equals(row.CreditNoteId, creditId, StringComparison.OrdinalIgnoreCase)))
            return;

        var amount = Math.Min(item.OpenAmount, credit.GrossTotal);
        item.OpenAmount = BillingMoney.Round(item.OpenAmount - amount, "EUR");
        if (item.OpenAmount < 0)
            item.OpenAmount = 0;
        item.Allocations.Add(new BillingAllocationStorage
        {
            InvoiceId = item.InvoiceId,
            CreditNoteId = creditId,
            Amount = amount,
            AllocatedUtc = _clock.UtcNow
        });
        await _store.UpdateAsync(OpenItemCollection, itemId, item);
        credit.DebtorId = item.DebtorId;
        await _store.UpdateAsync(DocumentCollection, creditId, credit);
    }

    internal async Task<bool> IsDebtorDocumentAsync(BillingDocumentStorage document)
        => await ResolveDebtorAsync(document) is not null;

    internal async Task<(string Id, BillingDebtorStorage Stored)?> ResolveDebtorAsync(BillingDocumentStorage document)
    {
        if (!string.IsNullOrWhiteSpace(document.DebtorId))
        {
            var stored = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, document.DebtorId);
            if (stored is not null)
                return (document.DebtorId, stored);
        }

        var kind = document.Payer?.Kind;
        if (string.IsNullOrWhiteSpace(kind) && !string.IsNullOrWhiteSpace(document.PayerId))
            kind = (await _store.GetAsync<BillingPayerStorage>(PayerCollection, document.PayerId))?.Kind;
        if (!BillingDebtorKind.IsDebtor(kind) || string.IsNullOrWhiteSpace(document.PayerId))
            return null;
        await EnsureDebtorForPayerAsync(document.PayerId);
        var found = await FindDebtorByPayerAsync(document.PayerId);
        return found;
    }

    internal async Task EnsureDebtorsForPayersAsync()
    {
        foreach (var id in (await _store.GetIndexAsync(PayerCollection)).Values.Distinct(StringComparer.Ordinal))
            await EnsureDebtorForPayerAsync(id);

        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var document = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (document is null || !BillingDocumentState.IsIssuedFamily(document.State))
                continue;
            if (IsInvoiceOrFinal(document.Type) || IsPrepayment(document.Type))
                await ApplyDebtorIssueAsync(id, document);
        }
    }

    internal async Task<decimal> DebtorLedgerBalanceAsync(string debtorId)
    {
        var chart = await _charts.CurrentAsync();
        var lines = await _ledger.ReadAllAsync();
        return lines
            .Where(line => string.Equals(line.AccountCode, chart.AccountsReceivable, StringComparison.OrdinalIgnoreCase)
                && string.Equals(line.DebtorId, debtorId, StringComparison.OrdinalIgnoreCase))
            .Sum(line => line.Debit - line.Credit);
    }

    private async Task<BillingDebtorPaymentDto> RecordDebtorPaymentLockedAsync(string debtorId, BillingDebtorStorage debtor, BillingDebtorPaymentRequest request)
    {
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (!string.IsNullOrWhiteSpace(key))
        {
            foreach (var id in (await _store.GetIndexAsync(DebtorPaymentCollection)).Values.Distinct(StringComparer.Ordinal))
            {
                var existing = await _store.GetAsync<BillingDebtorPaymentStorage>(DebtorPaymentCollection, id);
                if (existing is not null && string.Equals(existing.IdempotencyKey, key, StringComparison.Ordinal))
                    return ToPaymentDto(id, existing);
            }
        }

        var amount = BillingMoney.Round(request.Amount, debtor.Currency ?? "EUR");
        if (request.Allocations is { Count: > 0 })
            await AssertAllocationsAllowedAsync(debtorId, amount, request.Allocations);

        var stored = new BillingDebtorPaymentStorage
        {
            DebtorId = debtorId,
            Amount = amount,
            Unallocated = amount,
            Method = string.IsNullOrWhiteSpace(request.Method) ? "transfer" : request.Method.Trim(),
            Reference = request.Reference,
            PostedUtc = _clock.UtcNow,
            IdempotencyKey = key,
            CreatedBy = request.CreatedBy
        };
        var paymentId = await _store.CreateAsync(DebtorPaymentCollection, "pay-" + Guid.NewGuid().ToString("N"), stored);

        var chart = await _charts.CurrentAsync();
        await _posting.PostBalancedAsync(
            stored.PostedUtc,
            "debtor_payment",
            "Debtor payment " + (stored.Reference ?? paymentId),
            stored.Amount,
            chart.Cash,
            "asset",
            chart.AccountsReceivable,
            "asset",
            payerName: debtor.Name,
            sourceType: "debtor-payment",
            sourceId: paymentId,
            createdBy: stored.CreatedBy,
            method: stored.Method,
            reference: stored.Reference,
            debtorId: debtorId);

        if (request.Allocations is { Count: > 0 })
            await ApplyAllocationsAsync(paymentId, stored, request.Allocations);
        await _store.UpdateAsync(DebtorPaymentCollection, paymentId, stored);
        if (request.Allocations is { Count: > 0 })
            foreach (var allocation in stored.Allocations.Where(a => !string.IsNullOrWhiteSpace(a.InvoiceId)).Select(a => a.InvoiceId!).Distinct(StringComparer.OrdinalIgnoreCase))
                await RederiveOpenItemAsync(allocation);
        return ToPaymentDto(paymentId, stored);
    }

    private async Task AssertAllocationsAllowedAsync(string debtorId, decimal paymentAmount, List<BillingAllocationDto> allocations)
    {
        var remainingPayment = paymentAmount;
        var reserved = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var allocation in allocations)
        {
            if (string.IsNullOrWhiteSpace(allocation.InvoiceId) || allocation.Amount <= 0)
                throw new BillingException("Each allocation needs an invoice and an amount.");
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, OpenItemId(allocation.InvoiceId))
                ?? throw new BillingException("Open item not found.", 404);
            if (!string.Equals(item.DebtorId, debtorId, StringComparison.OrdinalIgnoreCase))
                throw new BillingException("That invoice does not belong to this debtor.");
            reserved.TryGetValue(allocation.InvoiceId, out var already);
            if (allocation.Amount - (item.OpenAmount - already) > 0.009m)
                throw new BillingException("An allocation cannot exceed the invoice open amount.");
            if (allocation.Amount - remainingPayment > 0.009m)
                throw new BillingException("An allocation cannot exceed the unallocated payment amount.");
            reserved[allocation.InvoiceId] = already + allocation.Amount;
            remainingPayment -= allocation.Amount;
        }
    }

    private async Task ApplyAllocationsAsync(string paymentId, BillingDebtorPaymentStorage payment, List<BillingAllocationDto> allocations)
    {
        foreach (var allocation in allocations)
        {
            if (string.IsNullOrWhiteSpace(allocation.InvoiceId) || allocation.Amount <= 0)
                throw new BillingException("Each allocation needs an invoice and an amount.");
            if (payment.Allocations.Any(row =>
                string.Equals(row.InvoiceId, allocation.InvoiceId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.PaymentId, paymentId, StringComparison.OrdinalIgnoreCase)
                && row.Amount == allocation.Amount))
                continue;

            var itemId = OpenItemId(allocation.InvoiceId);
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId)
                ?? throw new BillingException("Open item not found.", 404);
            if (!string.Equals(item.DebtorId, payment.DebtorId, StringComparison.OrdinalIgnoreCase))
                throw new BillingException("That invoice does not belong to this debtor.");
            if (allocation.Amount - item.OpenAmount > 0.009m)
                throw new BillingException("An allocation cannot exceed the invoice open amount.");
            if (allocation.Amount - payment.Unallocated > 0.009m)
                throw new BillingException("An allocation cannot exceed the unallocated payment amount.");

            item.OpenAmount = BillingMoney.Round(item.OpenAmount - allocation.Amount, "EUR");
            item.Allocations.Add(new BillingAllocationStorage
            {
                InvoiceId = allocation.InvoiceId,
                PaymentId = paymentId,
                Amount = allocation.Amount,
                AllocatedUtc = _clock.UtcNow
            });
            await _store.UpdateAsync(OpenItemCollection, itemId, item);
            payment.Unallocated = BillingMoney.Round(payment.Unallocated - allocation.Amount, "EUR");
            payment.Allocations.Add(new BillingAllocationStorage
            {
                InvoiceId = allocation.InvoiceId,
                PaymentId = paymentId,
                Amount = allocation.Amount,
                AllocatedUtc = _clock.UtcNow
            });
        }
    }

    private async Task<BillingDebtorDto> ToDebtorDtoAsync(string id, BillingDebtorStorage stored)
    {
        var aging = await AgingAsync(id);
        var balance = (await ListOpenItemsAsync(id)).Sum(row => row.OpenAmount);
        return new BillingDebtorDto(
            id, stored.PayerId, stored.Kind, stored.Name, stored.PaymentTermsDays, balance,
            aging.Current, aging.Days30, aging.Days60, aging.Days90, stored.Language, stored.Currency,
            stored.DunningPaused, stored.DunningPauseReason);
    }

    private async Task<(string Id, BillingDebtorStorage Stored)?> FindDebtorByPayerAsync(string payerId)
    {
        var id = DebtorStoreId(payerId);
        var stored = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, id);
        return stored is null ? null : (id, stored);
    }

    private static BillingOpenItemDto ToOpenItemDto(BillingOpenItemStorage stored) => new(
        stored.InvoiceId, stored.DebtorId, stored.Number, stored.IssueDate, stored.DueDate,
        stored.OriginalAmount, stored.OpenAmount, stored.BookingId, stored.Year,
        stored.Allocations.Select(row => new BillingAllocationDto(row.InvoiceId, row.PaymentId, row.CreditNoteId, row.Amount, row.AllocatedUtc)).ToList(),
        stored.DunningPaused, stored.DunningPauseReason, stored.DunningLevel,
        stored.DunningHistory.Select(h => new BillingDunningHistoryDto(h.Level, h.LevelName, h.Date, h.DunningDocumentId, h.ReferenceNumber, h.FeeAmount, h.InterestAmount)).ToList());

    private static BillingDebtorPaymentDto ToPaymentDto(string id, BillingDebtorPaymentStorage stored) => new(
        id, stored.DebtorId, stored.Amount, stored.Unallocated, stored.Method, stored.Reference, stored.PostedUtc, stored.IdempotencyKey,
        stored.Allocations.Select(row => new BillingAllocationDto(row.InvoiceId, row.PaymentId, row.CreditNoteId, row.Amount, row.AllocatedUtc)).ToList());

    private static bool AllocationsMatch(List<BillingAllocationStorage> stored, List<BillingAllocationDto> incoming)
        => stored.Count == incoming.Count
            && stored.Zip(incoming).All(pair =>
                string.Equals(pair.First.InvoiceId, pair.Second.InvoiceId, StringComparison.OrdinalIgnoreCase)
                && pair.First.Amount == pair.Second.Amount);

    internal static string DebtorStoreId(string payerId) => "d" + SanitizeId(payerId);
    internal static string OpenItemId(string invoiceId) => "o" + SanitizeId(invoiceId);
}
