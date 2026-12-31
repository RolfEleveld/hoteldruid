using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>Open invoice cover and the amount still billable on one charge.</summary>
internal static class BillingChargeMath
{
    public static void Normalize(BillingChargeStorage charge)
    {
        charge.Allocations ??= [];
        if (charge.Allocations.Count == 0 && !string.IsNullOrWhiteSpace(charge.InvoicedDocumentId))
        {
            charge.Allocations.Add(new BillingChargeAllocationStorage
            {
                DocumentId = charge.InvoicedDocumentId,
                Line = 1,
                InvoicedGross = charge.Gross,
                CreditedGross = 0
            });
        }
    }

    public static decimal ActiveInvoiced(BillingChargeStorage charge)
    {
        Normalize(charge);
        return charge.Allocations.Where(row => !row.Reopened).Sum(row => row.InvoicedGross - row.CreditedGross);
    }

    public static decimal ClosedCredited(BillingChargeStorage charge)
    {
        Normalize(charge);
        return charge.Allocations.Where(row => !row.Reopened).Sum(row => row.CreditedGross);
    }

    public static decimal RemainingBillable(BillingChargeStorage charge)
        => charge.Gross - ActiveInvoiced(charge) - ClosedCredited(charge);

    public static string? ActiveDocumentId(BillingChargeStorage charge)
    {
        Normalize(charge);
        return charge.Allocations.LastOrDefault(row => !row.Reopened && row.InvoicedGross - row.CreditedGross > 0)?.DocumentId
            ?? charge.Allocations.LastOrDefault(row => !row.Reopened)?.DocumentId;
    }

    public static void StampInvoice(BillingChargeStorage charge, string documentId, int line, decimal gross)
    {
        Normalize(charge);
        charge.Allocations.Add(new BillingChargeAllocationStorage
        {
            DocumentId = documentId,
            Line = line,
            InvoicedGross = gross,
            CreditedGross = 0
        });
        charge.InvoicedDocumentId = documentId;
    }

    public static void ApplyCredit(BillingChargeStorage charge, string documentId, decimal gross)
    {
        Normalize(charge);
        var left = gross;
        foreach (var row in charge.Allocations.Where(item => !item.Reopened && string.Equals(item.DocumentId, documentId, StringComparison.OrdinalIgnoreCase)))
        {
            var open = row.InvoicedGross - row.CreditedGross;
            if (open <= 0)
                continue;
            var take = Math.Min(open, left);
            row.CreditedGross += take;
            left -= take;
            if (left <= 0)
                break;
        }

        charge.InvoicedDocumentId = ActiveDocumentId(charge);
    }

    public static void Reopen(BillingChargeStorage charge, decimal amount)
    {
        Normalize(charge);
        var left = amount;
        foreach (var row in charge.Allocations.Where(item => !item.Reopened))
        {
            if (left <= 0)
                break;
            var credited = Math.Min(row.CreditedGross, left);
            row.CreditedGross -= credited;
            row.InvoicedGross -= credited;
            left -= credited;
        }

        charge.InvoicedDocumentId = ActiveDocumentId(charge);
    }
}
