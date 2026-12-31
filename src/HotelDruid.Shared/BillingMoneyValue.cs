namespace HotelDruid.Shared;

/// <summary>
/// A posted amount. Net plus tax is the gross. Billing never splits VAT again from a document line.
/// </summary>
public readonly record struct BillingMoneyValue(decimal Net, decimal Tax, decimal Gross)
{
    public static BillingMoneyValue From(decimal net, decimal tax, decimal gross)
    {
        if (net + tax != gross)
            throw new InvalidOperationException("Net plus tax must equal gross.");
        if (gross < 0 || net < 0 || tax < 0)
            throw new InvalidOperationException("A posted billing amount cannot be negative.");
        return new BillingMoneyValue(net, tax, gross);
    }

    public static BillingMoneyValue CityTax(decimal gross)
        => From(gross, 0, gross);
}
