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
    }
}
