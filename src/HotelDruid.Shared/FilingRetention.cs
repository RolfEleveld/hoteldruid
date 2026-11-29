namespace HotelDruid.Shared;

/// <summary>
/// How long the printed registration card is kept, counted from the departure date.
/// Germany keeps a foreign guest's card for one year (Bundesmeldegesetz § 30).
/// Austria keeps the guest register for seven years.
/// A standard without a stated period leaves the date blank.
/// </summary>
public static class FilingRetention
{
    public static int? Years(string? registrationStandard)
        => (registrationStandard ?? "").Trim().ToLowerInvariant() switch
        {
            GuestRegistration.GermanyId => 1,
            GuestRegistration.AustriaId => 7,
            _ => null
        };

    public static string Note(string? registrationStandard, DateOnly? departure, DateOnly today, string? language)
    {
        var years = Years(registrationStandard);
        if (years is null)
            return "";

        var until = (departure ?? today).AddYears(years.Value);
        var date = until.ToString("yyyy-MM-dd");
        return (language ?? "").Trim().ToLowerInvariant() switch
        {
            "de" => $"Aufzubewahren bis {date}. Das sind {years} Jahre nach der Abreise.",
            "it" => $"Da conservare fino al {date}. Sono {years} anni dopo la partenza.",
            "es" => $"Conservar hasta el {date}. Son {years} años después de la salida.",
            _ => $"Keep this card until {date}. That is {years} years after departure."
        };
    }
}
