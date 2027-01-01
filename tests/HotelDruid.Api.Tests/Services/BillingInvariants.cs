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
            (BillingService.IsInvoiceOrFinal(row.Doc.Type) || BillingService.IsPrepayment(row.Doc.Type))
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
        {
            Assert.False(string.IsNullOrWhiteSpace(charge.Charge.FolioId), "Charge " + charge.Id + " is not on a folio.");
            Assert.True(charge.Charge.Gross >= 0 && charge.Charge.Net >= 0 && charge.Charge.Tax >= 0, "Charge " + charge.Id + " is negative.");
            if (charge.Charge.Gross == 0)
                continue;
            var active = charge.Charge.Allocations?.Where(row => !row.Reopened).Sum(row => row.InvoicedGross - row.CreditedGross) ?? 0m;
            if ((charge.Charge.Allocations is null || charge.Charge.Allocations.Count == 0) && !string.IsNullOrWhiteSpace(charge.Charge.InvoicedDocumentId))
                active = charge.Charge.Gross;
            Assert.True(active >= -0.001m && active - charge.Charge.Gross <= 0.02m,
                "Charge " + charge.Id + " invoiced cover " + active + " is outside 0.." + charge.Charge.Gross + ".");
        }

        foreach (var issued in documents.Where(row => BillingDocumentState.IsIssuedFamily(row.Doc.State)))
        {
            var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, issued.Id);
            var gross = snapshot?.GrossTotal ?? issued.Doc.GrossTotal;
            var hasPrepayDeduction = (snapshot?.PrepaymentDeductions.Count ?? issued.Doc.PrepaymentDeductions.Count) > 0;
            Assert.True(hasPrepayDeduction ? gross >= 0 : gross > 0, "Issued document " + issued.Id + " has gross " + gross + ".");
            var issuedLines = snapshot?.Lines ?? issued.Doc.Lines;
            Assert.DoesNotContain(issuedLines, line =>
                !string.Equals(line.ChargeKind, LedgerChargeKind.PrepaymentDeduction, StringComparison.OrdinalIgnoreCase)
                && (line.Gross < 0 || line.Net < 0 || line.Tax < 0));
        }

        var chartNow = await services.GetRequiredService<IAccountChart>().CurrentAsync();
        foreach (var credit in documents.Where(row =>
            string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
            && BillingDocumentState.IsIssuedFamily(row.Doc.State)))
        {
            var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, credit.Id);
            var creditLines = snapshot?.Lines ?? credit.Doc.Lines;
            var bookingId = credit.Doc.BookingId;
            if (string.IsNullOrWhiteSpace(bookingId))
                continue;
            var bookingLedger = lines.Where(line => string.Equals(line.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (bookingLedger.Any(line => string.Equals(line.EntryType, "booking_policy_adjustment", StringComparison.OrdinalIgnoreCase)))
                continue;
            var relatedDoc = string.IsNullOrWhiteSpace(credit.Doc.RelatedDocumentId)
                ? null
                : documents.FirstOrDefault(d => string.Equals(d.Id, credit.Doc.RelatedDocumentId, StringComparison.OrdinalIgnoreCase)).Doc;
            if (relatedDoc is not null && BillingService.IsPrepayment(relatedDoc.Type))
                continue;

            var posted = bookingLedger.Where(line =>
                string.Equals(line.EntryType, "billing_credit_note", StringComparison.OrdinalIgnoreCase)
                && (line.SourceId ?? "").StartsWith(credit.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            var net = creditLines.Where(line => !line.CityTax).Sum(line => line.Net);
            var tax = creditLines.Sum(line => line.Tax);
            var city = creditLines.Where(line => line.CityTax).Sum(line => line.Gross);
            var gross = creditLines.Sum(line => line.Gross);
            var postedNet = posted.Where(line => line.AccountCode == chartNow.RoomRevenue || line.AccountCode == chartNow.OtherIncome).Sum(line => line.Debit - line.Credit);
            var postedTax = posted.Where(line => line.AccountCode == chartNow.OutputTax).Sum(line => line.Debit - line.Credit);
            var postedCity = posted.Where(line => line.AccountCode == chartNow.CityTax).Sum(line => line.Debit - line.Credit);
            var postedGross = posted.Where(line => line.AccountCode == chartNow.GuestLedger || line.AccountCode == chartNow.AccountsReceivable).Sum(line => line.Credit - line.Debit);
            Assert.True(Math.Abs(postedNet - net) < 0.02m, "Credit " + credit.Id + " ledger net " + postedNet + " != document net " + net + ".");
            Assert.True(Math.Abs(postedTax - tax) < 0.02m, "Credit " + credit.Id + " ledger tax " + postedTax + " != document tax " + tax + ".");
            Assert.True(Math.Abs(postedCity - city) < 0.02m, "Credit " + credit.Id + " ledger city tax " + postedCity + " != document city tax " + city + ".");
            Assert.True(Math.Abs(postedGross - gross) < 0.02m, "Credit " + credit.Id + " ledger gross " + postedGross + " != document gross " + gross + ".");
        }

        foreach (var booking in charges.GroupBy(row => row.Charge.BookingId ?? ""))
        {
            if (string.IsNullOrWhiteSpace(booking.Key))
                continue;
            var chargeNet = booking.Where(row => row.Charge.Gross > 0 && !row.Charge.CityTax).Sum(row => row.Charge.Net);
            var chargeTax = booking.Where(row => row.Charge.Gross > 0).Sum(row => row.Charge.Tax);
            var chargeCity = booking.Where(row => row.Charge.Gross > 0 && row.Charge.CityTax).Sum(row => row.Charge.Gross);
            var bookingLedger = lines.Where(line => string.Equals(line.BookingId, booking.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            var originating = bookingLedger.Where(line =>
                !string.Equals(line.SourceType, "billing-document", StringComparison.OrdinalIgnoreCase)
                && !(line.EntryType ?? "").Contains("billing_", StringComparison.OrdinalIgnoreCase)).ToList();
            var ledgerNet = originating.Where(line => line.AccountCode == chartNow.RoomRevenue || line.AccountCode == chartNow.OtherIncome).Sum(line => line.Credit - line.Debit);
            var ledgerTax = originating.Where(line => line.AccountCode == chartNow.OutputTax).Sum(line => line.Credit - line.Debit);
            var ledgerCity = originating.Where(line => line.AccountCode == chartNow.CityTax).Sum(line => line.Credit - line.Debit);
            if (booking.Any(row => row.Charge.Gross > 0))
            {
                Assert.True(Math.Abs(ledgerNet - chargeNet) < 0.05m, "Booking " + booking.Key + " ledger revenue " + ledgerNet + " != charge net " + chargeNet + ".");
                Assert.True(Math.Abs(ledgerTax - chargeTax) < 0.05m, "Booking " + booking.Key + " ledger VAT " + ledgerTax + " != charge tax " + chargeTax + ".");
                Assert.True(Math.Abs(ledgerCity - chargeCity) < 0.05m, "Booking " + booking.Key + " ledger city tax " + ledgerCity + " != charge city tax " + chargeCity + ".");
            }
        }

        var chargesByBooking = charges
            .Where(row => !string.IsNullOrWhiteSpace(row.Charge.BookingId))
            .GroupBy(row => row.Charge.BookingId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var (bookingId, bookingCharges) in chargesByBooking)
        {
            foreach (var charge in bookingCharges.Where(row => row.Charge.Gross > 0))
            {
                var billed = charge.Charge.Allocations?.Where(row => !row.Reopened).Sum(row => row.InvoicedGross - row.CreditedGross) ?? 0m;
                Assert.True(billed >= -0.02m && billed - charge.Charge.Gross <= 0.02m,
                    "Charge " + charge.Id + " billed " + billed + " is outside 0.." + charge.Charge.Gross + ".");
            }

            var chargeable = bookingCharges.Sum(row => row.Charge.Gross);
            var singleInvoices = documents.Where(row =>
                BillingService.IsInvoiceOrFinal(row.Doc.Type)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && string.IsNullOrWhiteSpace(row.Doc.GroupKey)
                && string.Equals(row.Doc.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)).ToList();
            var singlePrepays = documents.Where(row =>
                BillingService.IsPrepayment(row.Doc.Type)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && string.IsNullOrWhiteSpace(row.Doc.GroupKey)
                && string.Equals(row.Doc.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (singleInvoices.Count > 0)
            {
                var invoiced = 0m;
                foreach (var invoice in singleInvoices)
                {
                    var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoice.Id);
                    invoiced += snapshot?.GrossTotal ?? invoice.Doc.GrossTotal;
                    invoiced -= documents.Where(row =>
                        string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                        && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                        && string.Equals(row.Doc.RelatedDocumentId, invoice.Id, StringComparison.OrdinalIgnoreCase))
                        .Sum(row => row.Doc.GrossTotal);
                }

                var prepayNet = 0m;
                foreach (var prepay in singlePrepays)
                {
                    var pSnap = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, prepay.Id);
                    prepayNet += pSnap?.GrossTotal ?? prepay.Doc.GrossTotal;
                    prepayNet -= documents.Where(row =>
                        string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                        && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                        && string.Equals(row.Doc.RelatedDocumentId, prepay.Id, StringComparison.OrdinalIgnoreCase))
                        .Sum(row => row.Doc.GrossTotal);
                }
                var netBilled = invoiced + prepayNet;
                Assert.True(netBilled - chargeable <= 0.05m,
                    "Booking " + bookingId + " final + prepayment - credits (" + netBilled + ") exceed chargeable " + chargeable + ".");
                var remainingOpen = bookingCharges.Sum(row => BillingChargeMath.RemainingBillable(row.Charge));
                if (singlePrepays.Count > 0 && remainingOpen <= 0.01m && !bookingCharges.Any(c => c.Charge.Gross == 0))
                {
                    Assert.True(Math.Abs(netBilled - chargeable) <= 0.05m,
                        "Booking " + bookingId + " final + prepayment - credits (" + netBilled + ") != chargeable (" + chargeable + ").");
                }

                var prepaidDocs = singleInvoices.Count(row => row.Doc.PrepaidAmount > 0);
                Assert.True(prepaidDocs <= 1, "Booking " + bookingId + " deducted the same prepayment on more than one folio invoice.");
            }
        }

        var groupInvoices = documents.Where(row =>
            string.Equals(row.Doc.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && BillingDocumentState.IsIssuedFamily(row.Doc.State)
            && !string.IsNullOrWhiteSpace(row.Doc.GroupKey)).ToList();
        foreach (var group in groupInvoices.GroupBy(row => row.Doc.GroupKey!, StringComparer.OrdinalIgnoreCase))
        {
            var memberIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var invoice in group)
            {
                if (!string.IsNullOrWhiteSpace(invoice.Doc.BookingId))
                    memberIds.Add(invoice.Doc.BookingId);
                if (invoice.Doc.BookingIds is not null)
                    foreach (var bid in invoice.Doc.BookingIds)
                        if (!string.IsNullOrWhiteSpace(bid))
                            memberIds.Add(bid);
            }

            var groupChargeable = memberIds.Sum(bid => chargesByBooking.TryGetValue(bid, out var list) ? list.Sum(row => row.Charge.Gross) : 0m);
            var relatedInvoices = documents.Where(row =>
                string.Equals(row.Doc.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && (string.Equals(row.Doc.GroupKey, group.Key, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(row.Doc.BookingId) && memberIds.Contains(row.Doc.BookingId)))).ToList();
            var groupInvoiced = 0m;
            foreach (var invoice in relatedInvoices)
            {
                var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoice.Id);
                groupInvoiced += snapshot?.GrossTotal ?? invoice.Doc.GrossTotal;
                groupInvoiced -= documents.Where(row =>
                    string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                    && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                    && string.Equals(row.Doc.RelatedDocumentId, invoice.Id, StringComparison.OrdinalIgnoreCase))
                    .Sum(row => row.Doc.GrossTotal);
            }

            Assert.True(groupInvoiced - groupChargeable <= 0.05m,
                "Group " + group.Key + " invoices minus credit notes " + groupInvoiced + " exceed chargeable " + groupChargeable + ".");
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

            var charts = services.GetRequiredService<IAccountChart>();
            var chart = await charts.CurrentAsync();
            var receivable = lines
                .Where(line => string.Equals(line.AccountCode, chart.AccountsReceivable, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(line.DebtorId, id, StringComparison.OrdinalIgnoreCase))
                .Sum(line => line.Debit - line.Credit);
            if (open > 0 || receivable != 0 || unallocated > 0)
                Assert.True(Math.Abs(receivable - (open - unallocated)) < 0.05m,
                    "Debtor " + id + " receivable " + receivable + " does not match open items " + open + " minus unallocated " + unallocated + ".");
        }

        // Open-item settlement: every stored open item of an issued document is
        // gross − allocated payments − credits (+ dunning fees and interest while something is still open).
        foreach (var itemId in (await store.GetIndexAsync(BillingService.OpenItemCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var item = await store.GetAsync<BillingOpenItemStorage>(BillingService.OpenItemCollection, itemId);
            if (item is null || string.IsNullOrWhiteSpace(item.InvoiceId))
                continue;
            var match = documents.FirstOrDefault(row => string.Equals(row.Id, item.InvoiceId, StringComparison.OrdinalIgnoreCase));
            if (match.Doc is null || !BillingDocumentState.IsIssuedFamily(match.Doc.State))
                continue;
            if (!BillingService.IsInvoiceOrFinal(match.Doc.Type) && !BillingService.IsPrepayment(match.Doc.Type))
                continue;
            var snapshot = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, match.Id);
            var gross = snapshot?.GrossTotal ?? match.Doc.GrossTotal;
            if (!string.IsNullOrWhiteSpace(item.DebtorId))
                gross = Math.Max(0m, gross - match.Doc.PrepaidAmount);
            var credited = documents.Where(row =>
                string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && string.Equals(row.Doc.RelatedDocumentId, match.Id, StringComparison.OrdinalIgnoreCase))
                .Sum(row => row.Doc.GrossTotal);
            var paid = item.Allocations.Where(a => string.IsNullOrWhiteSpace(a.CreditNoteId)).Sum(a => a.Amount);
            var baseOpen = Math.Max(0m, gross - credited - paid);
            var extras = item.DunningHistory.Sum(h => h.FeeAmount + h.InterestAmount);
            var expected = baseOpen <= 0 ? 0m : baseOpen + extras;
            Assert.True(Math.Abs(item.OpenAmount - expected) < 0.02m,
                "Open item of " + match.Id + " is " + item.OpenAmount + " but gross " + gross + " − payments " + paid + " − credits " + credited + " gives " + expected + ".");
        }

        // Prepayment invariants: sum of prepayment deductions <= prepayments invoiced - credited
        foreach (var prepay in documents.Where(row =>
            BillingService.IsPrepayment(row.Doc.Type)
            && BillingDocumentState.IsIssuedFamily(row.Doc.State)))
        {
            var pSnap = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, prepay.Id);
            var pGross = pSnap?.GrossTotal ?? prepay.Doc.GrossTotal;
            var pCredited = documents.Where(row =>
                string.Equals(row.Doc.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)
                && string.Equals(row.Doc.RelatedDocumentId, prepay.Id, StringComparison.OrdinalIgnoreCase))
                .Sum(row => row.Doc.GrossTotal);
            var maxDeductible = pGross - pCredited;
            Assert.True(prepay.Doc.DeductedAmount - maxDeductible <= 0.02m,
                "Prepayment " + prepay.Id + " deducted " + prepay.Doc.DeductedAmount + " exceeds remaining " + maxDeductible + ".");

            var deductedAcrossFinals = 0m;
            foreach (var finalDoc in documents.Where(row =>
                BillingService.IsInvoiceOrFinal(row.Doc.Type)
                && BillingDocumentState.IsIssuedFamily(row.Doc.State)))
            {
                var fSnap = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, finalDoc.Id);
                var deductions = fSnap?.PrepaymentDeductions ?? finalDoc.Doc.PrepaymentDeductions;
                deductedAcrossFinals += deductions
                    .Where(d => string.Equals(d.PrepaymentDocumentId, prepay.Id, StringComparison.OrdinalIgnoreCase))
                    .Sum(d => d.Gross);
            }
            Assert.True(deductedAcrossFinals - maxDeductible <= 0.02m,
                "Sum of deductions (" + deductedAcrossFinals + ") for prepayment " + prepay.Id + " exceeds " + maxDeductible + ".");
            Assert.True(Math.Abs(deductedAcrossFinals - prepay.Doc.DeductedAmount) <= 0.02m,
                "Prepayment " + prepay.Id + " tracked DeductedAmount (" + prepay.Doc.DeductedAmount + ") != sum of final deductions (" + deductedAcrossFinals + ").");
        }
    }
}
