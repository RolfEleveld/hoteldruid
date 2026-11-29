namespace HotelDruid.Shared;

/// <summary>
/// A stay as the booker cycle sees it. An empty booker means the guest booked the room.
/// </summary>
public sealed record BookerStay(
    string? BookerId,
    string? ClientId,
    DateOnly? Departure,
    DateOnly? ActualDeparture,
    string? Status,
    double? RoomTotal);

public sealed record BookerTerms(decimal CommissionPercent, decimal DiscountPercent);

/// <summary>
/// One booker at the close of a billing cycle. The room total is reduced by the discount,
/// and the commission is a percent of what remains. The PHP client stored that percent as commissioni.
/// </summary>
public sealed record BookerLine(
    string BookerId,
    int Stays,
    decimal RoomRevenue,
    decimal DiscountPercent,
    decimal Discount,
    decimal Contribution,
    decimal CommissionPercent,
    decimal Commission);

public sealed record BookerCycleRow(
    string BookerId,
    string Name,
    int Stays,
    decimal RoomRevenue,
    decimal DiscountPercent,
    decimal Discount,
    decimal Contribution,
    decimal CommissionPercent,
    decimal Commission);

/// <summary>
/// Closes a billing cycle for bookers who arranged more than one stay.
/// A guest who booked their own room once is left off.
/// </summary>
public static class BookerCycle
{
    public static string? Person(string? bookerId, string? clientId)
        => string.IsNullOrWhiteSpace(bookerId) ? Blank(clientId) : bookerId.Trim();

    public static IReadOnlyList<BookerLine> Close(
        IEnumerable<BookerStay> stays,
        IReadOnlyDictionary<string, BookerTerms> terms,
        DateOnly from,
        DateOnly to)
    {
        if (to < from)
            (from, to) = (to, from);

        var groups = new Dictionary<string, List<decimal>>(StringComparer.OrdinalIgnoreCase);
        foreach (var stay in stays)
        {
            if (Dropped(stay.Status))
                continue;
            var day = stay.ActualDeparture ?? stay.Departure;
            if (day is null || day.Value < from || day.Value > to)
                continue;
            var person = Person(stay.BookerId, stay.ClientId);
            if (person is null)
                continue;
            if (!groups.TryGetValue(person, out var amounts))
                groups[person] = amounts = new List<decimal>();
            amounts.Add(stay.RoomTotal is null ? 0m : Round((decimal)stay.RoomTotal.Value));
        }

        var rows = new List<BookerLine>();
        foreach (var (id, amounts) in groups)
        {
            if (amounts.Count < 2)
                continue;
            var revenue = Round(amounts.Sum());
            var term = TermsFor(terms, id);
            var discountPercent = Clamp(term.DiscountPercent);
            var commissionPercent = Clamp(term.CommissionPercent);
            var discount = Round(revenue * discountPercent / 100m);
            var contribution = Round(revenue - discount);
            var commission = Round(contribution * commissionPercent / 100m);
            rows.Add(new BookerLine(id, amounts.Count, revenue, discountPercent, discount, contribution, commissionPercent, commission));
        }

        return rows
            .OrderByDescending(row => row.Contribution)
            .ThenBy(row => row.BookerId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static BookerTerms TermsFor(IReadOnlyDictionary<string, BookerTerms> terms, string id)
    {
        if (terms.TryGetValue(id, out var direct))
            return direct;
        foreach (var pair in terms)
        {
            if (string.Equals(pair.Key, id, StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        }
        return new BookerTerms(0, 0);
    }

    private static bool Dropped(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return false;
        return status.Contains("cancel", StringComparison.OrdinalIgnoreCase)
            || status.Contains("void", StringComparison.OrdinalIgnoreCase)
            || status.Contains("deleted", StringComparison.OrdinalIgnoreCase)
            || status.Contains("no-show", StringComparison.OrdinalIgnoreCase)
            || status.Contains("noshow", StringComparison.OrdinalIgnoreCase)
            || status.Contains("no show", StringComparison.OrdinalIgnoreCase);
    }

    private static string? Blank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static decimal Clamp(decimal percent)
    {
        if (percent < 0)
            return 0;
        if (percent > 100)
            return 100;
        return percent;
    }

    private static decimal Round(decimal value)
        => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
