namespace HotelDruid.Shared;

/// <summary>
/// Tags for a Maintenance booking. Details stay in the reservation notes.
/// A missing or unknown value is treated as Maintenance so older files keep working.
/// </summary>
public static class ClosureCategories
{
    public const string Maintenance = "Maintenance";
    public const string Renovation = "Renovation";
    public const string Issue = "Issue";

    public static readonly string[] All = [Maintenance, Renovation, Issue];

    public static string Normalize(string? value)
    {
        if (string.Equals(value, Renovation, StringComparison.OrdinalIgnoreCase))
            return Renovation;
        if (string.Equals(value, Issue, StringComparison.OrdinalIgnoreCase))
            return Issue;
        return Maintenance;
    }

    public static string? Store(string? value, string? status)
    {
        if (!string.Equals(status?.Trim(), "Maintenance", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(value) ? null : Normalize(value);
        return string.IsNullOrWhiteSpace(value) ? null : Normalize(value);
    }
}
