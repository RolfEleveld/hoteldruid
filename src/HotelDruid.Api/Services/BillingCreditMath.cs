using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Builds credit-note lines from the issued invoice snapshot. VAT stays the snapshotted line VAT.</summary>
public static class BillingCreditMath
{
    public static List<BillingLineStorage> Full(IEnumerable<BillingLineStorage> original)
        => original.Select(Clone).ToList();

    public static List<BillingLineStorage> Remaining(IReadOnlyList<BillingLineStorage> original, IEnumerable<BillingLineStorage> credited, string currency)
    {
        var taken = credited
            .GroupBy(line => line.ChargeId ?? line.ChargeKind ?? line.Description ?? "")
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Gross), StringComparer.OrdinalIgnoreCase);
        var lines = new List<BillingLineStorage>();
        foreach (var line in original)
        {
            var key = line.ChargeId ?? line.ChargeKind ?? line.Description ?? "";
            if (!taken.TryGetValue(key, out var already) && !string.IsNullOrWhiteSpace(line.ChargeKind))
                taken.TryGetValue(line.ChargeKind, out already);
            var left = BillingMoney.Round(line.Gross - already, currency);
            if (left <= 0)
                continue;
            lines.Add(left == line.Gross ? Clone(line) : ScaleLine(line, left, currency));
        }

        return lines;
    }

    /// <summary>
    /// Allocates a partial credit to stay and adjustment lines first, using each line's own rate.
    /// City tax is credited only for the unstayed share passed in, never mixed into the stay VAT.
    /// </summary>
    public static List<BillingLineStorage> Partial(
        IReadOnlyList<BillingLineStorage> original,
        decimal stayCreditGross,
        decimal cityTaxCredit,
        string currency)
    {
        var lines = new List<BillingLineStorage>();
        var remaining = Math.Max(0, stayCreditGross);
        foreach (var line in original.Where(item => !item.CityTax))
        {
            if (remaining <= 0)
                break;
            var take = Math.Min(remaining, Math.Max(0, line.Gross));
            if (take <= 0)
                continue;
            lines.Add(ScaleLine(line, take, currency));
            remaining -= take;
        }

        if (cityTaxCredit > 0)
        {
            foreach (var line in original.Where(item => item.CityTax))
            {
                var take = Math.Min(cityTaxCredit, Math.Max(0, line.Gross));
                if (take <= 0)
                    continue;
                var credit = Clone(line);
                credit.Gross = BillingMoney.Round(take, currency);
                credit.Net = credit.Gross;
                credit.Tax = 0;
                credit.UnitAmount = credit.Gross;
                credit.BaseGross = credit.Gross;
                credit.BaseNet = credit.Net;
                lines.Add(credit);
                cityTaxCredit -= take;
            }
        }

        return lines;
    }

    public static BillingLineStorage ScaleLine(BillingLineStorage line, decimal targetGross, string currency)
    {
        if (line.Gross == 0)
            return Clone(line);
        var factor = targetGross / line.Gross;
        var gross = BillingMoney.Round(targetGross, currency);
        var tax = BillingMoney.Round(line.Tax * factor, currency);
        var net = BillingMoney.Round(gross - tax, currency);
        if (line.CityTax)
        {
            net = gross;
            tax = 0;
        }

        return new BillingLineStorage
        {
            Description = line.Description,
            Quantity = line.Quantity,
            UnitAmount = line.UnitAmount,
            Net = net,
            Tax = tax,
            Gross = gross,
            TaxCategory = line.TaxCategory,
            TaxRate = line.TaxRate,
            ExemptionReason = line.ExemptionReason,
            CityTax = line.CityTax,
            ChargeKind = line.ChargeKind,
            ChargeId = line.ChargeId,
            BaseNet = net,
            BaseTax = tax,
            BaseGross = gross
        };
    }

    public static BillingLineStorage Clone(BillingLineStorage line) => new()
    {
        Description = line.Description,
        Quantity = line.Quantity,
        UnitAmount = line.UnitAmount,
        Net = line.Net,
        Tax = line.Tax,
        Gross = line.Gross,
        TaxCategory = line.TaxCategory,
        TaxRate = line.TaxRate,
        ExemptionReason = line.ExemptionReason,
        CityTax = line.CityTax,
        ChargeKind = line.ChargeKind,
        ChargeId = line.ChargeId,
        BaseNet = line.BaseNet,
        BaseTax = line.BaseTax,
        BaseGross = line.BaseGross
    };
}
