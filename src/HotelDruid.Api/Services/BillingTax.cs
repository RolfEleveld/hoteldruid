using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Builds invoice lines and a tax breakdown from the booking ledger. City tax stays outside VAT.</summary>
public static class BillingTax
{
    public const string CityTaxExemptionReason = "City tax is a municipal levy collected for the local authority and is not subject to VAT.";

    public static (List<BillingLineStorage> Lines, List<BillingTaxBreakdownStorage> Breakdown) FromLedger(
        IEnumerable<LedgerEntry> lines,
        AccountChart chart,
        TaxPolicy tax,
        string currency,
        string baseCurrency,
        decimal exchangeRate)
    {
        var built = new List<BillingLineStorage>();
        foreach (var group in lines.GroupBy(JournalKey))
        {
            var room = Sum(group, chart.RoomRevenue);
            var other = Sum(group, chart.OtherIncome);
            var postedTax = Sum(group, chart.OutputTax);
            var city = Sum(group, chart.CityTax);
            if (room == 0 && other == 0 && postedTax == 0 && city == 0)
                continue;

            var described = group.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line.Notes)) ?? group.First();
            var description = string.IsNullOrWhiteSpace(described.Notes) ? "Stay" : described.Notes!;
            var kind = ResolveKind(group);

            if (room != 0 || (postedTax != 0 && other == 0 && city == 0))
            {
                var net = room;
                var vat = other == 0 ? postedTax : 0m;
                var line = VatLine(description, net, vat, tax.Stay, tax.Inclusive, currency, baseCurrency, exchangeRate);
                line.ChargeKind = kind is LedgerChargeKind.Other ? LedgerChargeKind.Stay : kind;
                built.Add(line);
            }

            if (other != 0)
            {
                var vat = room == 0 ? postedTax : 0m;
                var line = VatLine(description, other, vat, tax.Product ?? tax.Stay, tax.Inclusive, currency, baseCurrency, exchangeRate);
                line.ChargeKind = LedgerChargeKind.Extra;
                built.Add(line);
            }

            if (city != 0)
            {
                var amount = BillingMoney.Round(city, currency);
                built.Add(new BillingLineStorage
                {
                    Description = string.IsNullOrWhiteSpace(description) ? "City tax" : description,
                    Quantity = 1,
                    UnitAmount = amount,
                    Net = amount,
                    Tax = 0,
                    Gross = amount,
                    TaxCategory = BillingTaxCategory.CityTax,
                    TaxRate = 0,
                    ExemptionReason = CityTaxExemptionReason,
                    CityTax = true,
                    BaseNet = BillingMoney.ToBase(amount, exchangeRate, baseCurrency),
                    BaseTax = 0,
                    BaseGross = BillingMoney.ToBase(amount, exchangeRate, baseCurrency),
                    ChargeKind = LedgerChargeKind.CityTax
                });
            }
        }

        return (built, Breakdown(built, currency, baseCurrency, exchangeRate));
    }

    public static List<BillingTaxBreakdownStorage> Breakdown(
        IEnumerable<BillingLineStorage> lines,
        string currency,
        string baseCurrency,
        decimal exchangeRate)
    {
        return lines
            .GroupBy(line => (Category: line.TaxCategory ?? BillingTaxCategory.Standard, line.TaxRate, Reason: line.ExemptionReason ?? "", line.CityTax))
            .Select(group =>
            {
                var net = BillingMoney.Round(group.Sum(line => line.Net), currency);
                var tax = BillingMoney.Round(group.Sum(line => line.Tax), currency);
                var gross = BillingMoney.Round(group.Sum(line => line.Gross), currency);
                return new BillingTaxBreakdownStorage
                {
                    TaxCategory = group.Key.Category,
                    TaxRate = group.Key.TaxRate,
                    Net = net,
                    Tax = tax,
                    Gross = gross,
                    ExemptionReason = string.IsNullOrWhiteSpace(group.Key.Reason) ? null : group.Key.Reason,
                    CityTax = group.Key.CityTax,
                    BaseNet = BillingMoney.ToBase(net, exchangeRate, baseCurrency),
                    BaseTax = BillingMoney.ToBase(tax, exchangeRate, baseCurrency),
                    BaseGross = BillingMoney.ToBase(gross, exchangeRate, baseCurrency)
                };
            })
            .OrderBy(row => row.CityTax)
            .ThenBy(row => row.TaxRate)
            .ToList();
    }

    public static void StampTotals(BillingDocumentStorage document)
    {
        var currency = document.Currency ?? "EUR";
        document.NetTotal = BillingMoney.Round(document.Lines.Where(line => !line.CityTax).Sum(line => line.Net), currency);
        document.TaxTotal = BillingMoney.Round(document.Lines.Sum(line => line.Tax), currency);
        document.CityTaxTotal = BillingMoney.Round(document.Lines.Where(line => line.CityTax).Sum(line => line.Gross), currency);
        document.GrossTotal = BillingMoney.Round(document.Lines.Sum(line => line.Gross), currency);
        document.BaseNetTotal = BillingMoney.ToBase(document.NetTotal, document.ExchangeRate, document.BaseCurrency);
        document.BaseTaxTotal = BillingMoney.ToBase(document.TaxTotal, document.ExchangeRate, document.BaseCurrency);
        document.BaseGrossTotal = BillingMoney.ToBase(document.GrossTotal, document.ExchangeRate, document.BaseCurrency);
        document.TaxBreakdown = Breakdown(document.Lines, currency, document.BaseCurrency ?? currency, document.ExchangeRate);
    }

    private static BillingLineStorage VatLine(
        string description,
        decimal postedNet,
        decimal postedTax,
        decimal? rate,
        bool inclusive,
        string currency,
        string baseCurrency,
        decimal exchangeRate)
    {
        decimal net;
        decimal tax;
        decimal gross;
        if (postedTax != 0 || postedNet != 0)
        {
            net = BillingMoney.Round(postedNet, currency);
            tax = BillingMoney.Round(postedTax, currency);
            gross = BillingMoney.Round(net + tax, currency);
        }
        else
        {
            (gross, net, tax) = BillingMoney.Split(postedNet, rate, inclusive, currency);
        }

        var category = tax > 0 || (rate is > 0)
            ? BillingTaxCategory.Standard
            : BillingTaxCategory.Zero;
        var appliedRate = category == BillingTaxCategory.Standard ? rate ?? 0 : 0;
        return new BillingLineStorage
        {
            Description = description,
            Quantity = 1,
            UnitAmount = inclusive ? gross : net,
            Net = net,
            Tax = tax,
            Gross = gross,
            TaxCategory = category,
            TaxRate = appliedRate,
            ExemptionReason = null,
            CityTax = false,
            BaseNet = BillingMoney.ToBase(net, exchangeRate, baseCurrency),
            BaseTax = BillingMoney.ToBase(tax, exchangeRate, baseCurrency),
            BaseGross = BillingMoney.ToBase(gross, exchangeRate, baseCurrency)
        };
    }

    public static string ResolveKind(IEnumerable<LedgerEntry> group)
    {
        foreach (var line in group)
        {
            if (!string.IsNullOrWhiteSpace(line.ChargeKind))
                return line.ChargeKind!;
        }

        return LedgerChargeKind.FromEntryType(group.FirstOrDefault()?.EntryType);
    }

    private static decimal Sum(IEnumerable<LedgerEntry> lines, string account)
        => lines.Where(line => line.AccountCode == account).Sum(line => line.Credit - line.Debit);

    private static string JournalKey(LedgerEntry line)
        => string.IsNullOrWhiteSpace(line.JournalId) ? line.Id ?? string.Empty : line.JournalId;
}
