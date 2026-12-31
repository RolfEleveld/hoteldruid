namespace HotelDruid.Shared;

/// <summary>Typed ledger charge. Invoice lines use this instead of the free-text description.</summary>
public static class LedgerChargeKind
{
    public const string Stay = "Stay";
    public const string Adjustment = "Adjustment";
    public const string CityTax = "CityTax";
    public const string Extra = "Extra";
    public const string Commission = "Commission";
    public const string Reversal = "Reversal";
    public const string Payment = "Payment";
    public const string Prepayment = "Prepayment";
    public const string PrepaymentDeduction = "PrepaymentDeduction";
    public const string DunningFee = "DunningFee";
    public const string Other = "Other";

    public static string FromEntryType(string? entryType)
    {
        var type = entryType ?? "";
        if (type.Contains("city_tax", StringComparison.OrdinalIgnoreCase))
            return CityTax;
        if (type.Contains("policy_adjustment", StringComparison.OrdinalIgnoreCase)
            || type.Contains("cancellation", StringComparison.OrdinalIgnoreCase))
            return Adjustment;
        if (type.Contains("credit_note", StringComparison.OrdinalIgnoreCase)
            || type.Contains("reversal", StringComparison.OrdinalIgnoreCase))
            return Reversal;
        if (type.Contains("commission", StringComparison.OrdinalIgnoreCase))
            return Commission;
        if (type.Contains("extra", StringComparison.OrdinalIgnoreCase)
            || type.Contains("pos-sale", StringComparison.OrdinalIgnoreCase))
            return Extra;
        if (type.Contains("stay_charge", StringComparison.OrdinalIgnoreCase))
            return Stay;
        if (type.Contains("payment", StringComparison.OrdinalIgnoreCase)
            || type.Contains("deposit", StringComparison.OrdinalIgnoreCase)
            || type.Contains("refund", StringComparison.OrdinalIgnoreCase)
            || type.Contains("prepaid", StringComparison.OrdinalIgnoreCase))
            return Payment;
        return Other;
    }

    public static bool IsRoomCharge(string? kind)
        => kind is Stay or Adjustment or Reversal;
}
