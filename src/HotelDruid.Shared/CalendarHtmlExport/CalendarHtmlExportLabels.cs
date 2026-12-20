using System.Globalization;

namespace HotelDruid.Shared.CalendarHtmlExport;

public sealed record CalendarHtmlExportLabels(
    string Title,
    string Room,
    string Buildings,
    string AllBuildings,
    string DefaultBuilding,
    string Legend,
    string Reserved,
    string Occupied,
    string Guest,
    string UnknownGuest,
    string DueTag,
    string GuestGapTag,
    string EmptyMonth)
{
    public static CalendarHtmlExportLabels For(string? language)
    {
        var code = Normalize(language);
        return code switch
        {
            "de" => German,
            "it" => Italian,
            "es" => Spanish,
            _ => English
        };
    }

    public static CultureInfo Culture(string? language)
    {
        return Normalize(language) switch
        {
            "de" => CultureInfo.GetCultureInfo("de-DE"),
            "it" => CultureInfo.GetCultureInfo("it-IT"),
            "es" => CultureInfo.GetCultureInfo("es-ES"),
            _ => CultureInfo.GetCultureInfo("en-US")
        };
    }

    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return "en";
        }

        var code = language.Trim().ToLowerInvariant();
        var dash = code.IndexOf('-');
        if (dash > 0)
        {
            code = code[..dash];
        }

        return code is "de" or "it" or "es" or "en" ? code : "en";
    }

    public static readonly CalendarHtmlExportLabels English = new(
        Title: "Room Calendar",
        Room: "Room",
        Buildings: "Buildings",
        AllBuildings: "All buildings",
        DefaultBuilding: "Default building",
        Legend: "Legend",
        Reserved: "Reserved",
        Occupied: "Occupied",
        Guest: "Guest",
        UnknownGuest: "Unknown guest",
        DueTag: "due {0}",
        GuestGapTag: "{0}/{1}",
        EmptyMonth: "No rooms available.");

    public static readonly CalendarHtmlExportLabels German = new(
        Title: "Zimmerkalender",
        Room: "Zimmer",
        Buildings: "Gebäude",
        AllBuildings: "Alle Gebäude",
        DefaultBuilding: "Standardgebäude",
        Legend: "Legende",
        Reserved: "Reserviert",
        Occupied: "Belegt",
        Guest: "Gast",
        UnknownGuest: "Unbekannter Gast",
        DueTag: "offen {0}",
        GuestGapTag: "{0}/{1}",
        EmptyMonth: "Keine Zimmer verfügbar.");

    public static readonly CalendarHtmlExportLabels Italian = new(
        Title: "Calendario camere",
        Room: "Camera",
        Buildings: "Edifici",
        AllBuildings: "Tutti gli edifici",
        DefaultBuilding: "Edificio predefinito",
        Legend: "Legenda",
        Reserved: "Prenotata",
        Occupied: "Occupata",
        Guest: "Ospite",
        UnknownGuest: "Ospite sconosciuto",
        DueTag: "da incassare {0}",
        GuestGapTag: "{0}/{1}",
        EmptyMonth: "Nessuna camera disponibile.");

    public static readonly CalendarHtmlExportLabels Spanish = new(
        Title: "Calendario de habitaciones",
        Room: "Habitación",
        Buildings: "Edificios",
        AllBuildings: "Todos los edificios",
        DefaultBuilding: "Edificio predeterminado",
        Legend: "Leyenda",
        Reserved: "Reservada",
        Occupied: "Ocupada",
        Guest: "Huésped",
        UnknownGuest: "Huésped desconocido",
        DueTag: "por cobrar {0}",
        GuestGapTag: "{0}/{1}",
        EmptyMonth: "No hay habitaciones disponibles.");
}
