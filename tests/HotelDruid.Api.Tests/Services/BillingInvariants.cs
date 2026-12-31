using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Api.Tests.Services;

/// <summary>Checks the billing books after a scenario. A failure names the broken rule.</summary>
public static class BillingInvariants
{
    public static async Task AssertAsync(IServiceProvider services)
    {
        var store = services.GetRequiredService<IKeyValueStore>();
        var ledger = services.GetRequiredService<ILedgerRepository>();
        var lines = await ledger.ReadAllAsync();

        foreach (var journal in lines.GroupBy(line => line.JournalId ?? line.Id))
        {
            var debit = journal.Sum(line => line.Debit);
            var credit = journal.Sum(line => line.Credit);
            Assert.True(Math.Abs(debit - credit) < 0.02m, "Journal " + journal.Key + " does not balance.");
        }

        var keys = lines
            .Where(line => !string.IsNullOrWhiteSpace(line.IdempotencyKey))
            .GroupBy(line => line.IdempotencyKey + "|" + line.AccountCode + "|" + line.Debit + "|" + line.Credit);
        foreach (var key in keys)
            Assert.True(key.Count() == 1, "Ledger idempotency key repeated: " + key.Key);

        var documents = new List<(string Id, BillingDocumentStorage Doc)>();
        foreach (var id in (await store.GetIndexAsync(BillingService.DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var doc = await store.GetAsync<BillingDocumentStorage>(BillingService.DocumentCollection, id);
            if (doc is not null)
                documents.Add((id, doc));
        }

        foreach (var invoice in documents.Where(row =>
            string.Equals(row.Doc.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && BillingDocumentState.IsIssuedFamily(row.Doc.State)))
        {
            var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoice.Id);
            var gross = snapshot?.GrossTotal ?? invoice.Doc.GrossTotal;
            var credits = documents.Where(row =>
                string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && string.Equals(row.Doc.RelatedDocumentId, invoice.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var credited = credits.Sum(row => row.Doc.GrossTotal);
            Assert.True(credited - gross <= 0.02m, "Invoice " + invoice.Id + " was credited beyond its gross.");

            foreach (var credit in credits)
            {
                var creditSnap = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, credit.Id);
                var creditLines = creditSnap?.Lines ?? credit.Doc.Lines;
                var original = snapshot?.Lines ?? invoice.Doc.Lines;
                foreach (var line in creditLines.Where(item => !item.CityTax))
                {
                    var match = original.FirstOrDefault(item => !item.CityTax && item.TaxRate == line.TaxRate);
                    if (match is null || match.Gross == 0)
                        continue;
                    var expectedTax = BillingMoney.Round(match.Tax * (line.Gross / match.Gross), snapshot?.Currency ?? "EUR");
                    Assert.True(Math.Abs(line.Tax - expectedTax) < 0.03m || line.Gross == match.Gross && line.Tax == match.Tax,
                        "Credit VAT " + line.Tax + " does not follow the credited line VAT " + match.Tax + ".");
                }
            }
        }

        var charges = new List<(string Id, BillingChargeStorage Charge)>();
        foreach (var id in (await store.GetIndexAsync(BillingService.ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var charge = await store.GetAsync<BillingChargeStorage>(BillingService.ChargeCollection, id);
            if (charge is not null)
                charges.Add((id, charge));
        }

        foreach (var charge in charges)
            Assert.False(string.IsNullOrWhiteSpace(charge.Charge.FolioId), "Charge " + charge.Id + " is not on a folio.");

        foreach (var booking in charges.GroupBy(row => row.Charge.BookingId ?? ""))
        {
            if (string.IsNullOrWhiteSpace(booking.Key))
                continue;
            var chargeable = booking.Sum(row => row.Charge.Gross);
            var bookingInvoices = documents.Where(row =>
                string.Equals(row.Doc.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && (string.Equals(row.Doc.BookingId, booking.Key, StringComparison.OrdinalIgnoreCase)
                    || row.Doc.BookingIds?.Contains(booking.Key, StringComparer.OrdinalIgnoreCase) == true)).ToList();
            if (bookingInvoices.Count == 0)
                continue;
            var invoiced = 0m;
            foreach (var invoice in bookingInvoices)
            {
                var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoice.Id);
                invoiced += snapshot?.GrossTotal ?? invoice.Doc.GrossTotal;
                invoiced -= documents.Where(row =>
                    string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                    && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                    && string.Equals(row.Doc.RelatedDocumentId, invoice.Id, StringComparison.OrdinalIgnoreCase))
                    .Sum(row => row.Doc.GrossTotal);
            }

            if (booking.All(row => !string.IsNullOrWhiteSpace(row.Charge.InvoicedDocumentId))
                && bookingInvoices.All(row => string.IsNullOrWhiteSpace(row.Doc.GroupKey)))
                Assert.True(Math.Abs(invoiced - chargeable) < 0.05m,
                    "Booking " + booking.Key + " folio invoices minus credit notes " + invoiced + " do not match chargeable " + chargeable + ".");
        }

        foreach (var id in (await store.GetIndexAsync(BillingService.DebtorCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var debtor = await store.GetAsync<BillingDebtorStorage>(BillingService.DebtorCollection, id);
            if (debtor is null)
                continue;
            var open = 0m;
            foreach (var itemId in (await store.GetIndexAsync(BillingService.OpenItemCollection)).Values.Distinct(StringComparer.Ordinal))
            {
                var item = await store.GetAsync<BillingOpenItemStorage>(BillingService.OpenItemCollection, itemId);
                if (item is null || !string.Equals(item.DebtorId, id, StringComparison.OrdinalIgnoreCase))
                    continue;
                open += item.OpenAmount;
                var allocated = item.Allocations.Sum(row => row.Amount);
                Assert.True(allocated - item.OriginalAmount <= 0.02m, "Allocations on " + item.InvoiceId + " exceed the invoice.");
                Assert.True(item.OpenAmount >= -0.02m, "Open amount on " + item.InvoiceId + " is negative.");
            }

            var unallocated = 0m;
            foreach (var paymentId in (await store.GetIndexAsync(BillingService.DebtorPaymentCollection)).Values.Distinct(StringComparer.Ordinal))
            {
                var payment = await store.GetAsync<BillingDebtorPaymentStorage>(BillingService.DebtorPaymentCollection, paymentId);
                if (payment is null || !string.Equals(payment.DebtorId, id, StringComparison.OrdinalIgnoreCase))
                    continue;
                var allocated = payment.Allocations.Sum(row => row.Amount);
                Assert.True(allocated - payment.Amount <= 0.02m, "Payment " + paymentId + " is allocated beyond its amount.");
                unallocated += payment.Unallocated;
            }

            var ledger = services.GetRequiredService<ILedgerRepository>();
            var charts = services.GetRequiredService<IAccountChart>();
            var chart = await charts.CurrentAsync();
            var receivable = (await ledger.ReadAllAsync())
                .Where(line => string.Equals(line.AccountCode, chart.AccountsReceivable, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(line.DebtorId, id, StringComparison.OrdinalIgnoreCase))
                .Sum(line => line.Debit - line.Credit);
            if (open > 0 || receivable != 0 || unallocated > 0)
                Assert.True(Math.Abs(receivable - (open - unallocated)) < 0.05m,
                    "Debtor " + id + " receivable " + receivable + " does not match open items " + open + " minus unallocated " + unallocated + ".");
        }
    }
}
