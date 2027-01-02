using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

/// <summary>
/// INE Encuesta de Ocupación Hotelera (EOH) monthly XML export (ARCE / IRIA schema family).
/// Covers every day of the reporting month with arrivals, departures, overnight stays by origin,
/// and occupied rooms per INE IRIA upload manual (Feb 2026).
/// </summary>
public static class IneEohFormatter
{
    public const string Format = "es-ine-eoh-xml";
    public const string OfficialSpecUrl = "https://www.ine.es/daco/daco42/ocuphotel/eohm_13.pdf";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Spain?.IneEoh;
        var cfgErr = SpainComplianceRegistration.ValidateIneEoh(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.IneEohObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.IneEoh", cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.IneEohObligationId,
                "period", "period", "Reporting period", "PeriodTo", "PeriodTo must be on or after PeriodFrom."));
        }

        foreach (var stay in ActiveStays(context))
        {
            foreach (var g in stay.Guests)
            {
                if (string.IsNullOrWhiteSpace(g.Nation) && string.IsNullOrWhiteSpace(g.Nationality))
                {
                    missing.Add(new ComplianceMissingItem(
                        SpainComplianceRegistration.IneEohObligationId,
                        "guest", g.ClientId, SpainHospedajesValidation.FormatGuestLabel(stay, g),
                        "Nation", "Country of residence (Nation) is required for INE EOH."));
                }
            }
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.IneEoh!;
        var stays = ActiveStays(context).ToList();
        var rooms = settings.TotalRooms ?? context.TotalRooms;
        var beds = settings.TotalBeds ?? context.TotalBeds;

        var totalArrivals = 0;
        var totalNights = 0;
        var byOrigin = new SortedDictionary<string, (int Arrivals, int Nights)>(StringComparer.OrdinalIgnoreCase);

        foreach (var stay in stays)
        {
            var stayNights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (stayNights <= 0) continue;
            var arrivedInPeriod = stay.ArrivalDate >= context.PeriodFrom && stay.ArrivalDate <= context.PeriodTo;

            foreach (var g in stay.Guests)
            {
                var origin = (g.Nation ?? g.Nationality ?? "ES").Trim().ToUpperInvariant();
                var cur = byOrigin.GetValueOrDefault(origin);
                var arr = arrivedInPeriod ? 1 : 0;
                byOrigin[origin] = (cur.Arrivals + arr, cur.Nights + stayNights);
                totalArrivals += arr;
                totalNights += stayNights;
            }
        }

        var dayElements = new List<XElement>();
        var totalOccupiedRoomDays = 0;
        for (var day = context.PeriodFrom; day <= context.PeriodTo; day = day.AddDays(1))
        {
            var occRooms = stays
                .Where(s => s.ArrivalDate <= day && s.DepartureDate > day)
                .Select(s => s.RoomId ?? s.BookingId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var dayArrivals = stays.Where(s => s.ArrivalDate == day).Sum(s => s.Guests.Count);
            var dayDepartures = stays.Where(s => s.DepartureDate == day).Sum(s => s.Guests.Count);
            var dayGuests = stays.Where(s => s.ArrivalDate <= day && s.DepartureDate > day).Sum(s => s.Guests.Count);
            totalOccupiedRoomDays += occRooms;

            dayElements.Add(new XElement("DIA",
                new XAttribute("fecha", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XElement("ENTRADAS", dayArrivals),
                new XElement("SALIDAS", dayDepartures),
                new XElement("PERNOCTACIONES", dayGuests),
                new XElement("HABITACIONES_OCUPADAS", occRooms)));
        }

        var root = new XElement("ENCUESTA",
            new XElement("CABECERA",
                new XElement("FECHA_REFERENCIA",
                    new XElement("MES", context.PeriodFrom.Month.ToString("00", CultureInfo.InvariantCulture)),
                    new XElement("ANYO", context.PeriodFrom.Year.ToString(CultureInfo.InvariantCulture))),
                new XElement("NUMERO_ORDEN", settings.EstablishmentOrderNumber!.Trim()),
                new XElement("EMAIL_INFORMANTE", settings.InformantEmail!.Trim()),
                new XElement("PROVINCIA", settings.ProvinceCode!.Trim()),
                new XElement("CATEGORIA", settings.Category ?? "3*"),
                new XElement("HABITACIONES", rooms),
                new XElement("PLAZAS", beds)),
            new XElement("ALOJAMIENTO",
                new XElement("TOTAL_ENTRADAS", totalArrivals),
                new XElement("TOTAL_PERNOCTACIONES", totalNights),
                new XElement("TOTAL_HABITACIONES_OCUPADAS", totalOccupiedRoomDays),
                new XElement("RESIDENCIA",
                    byOrigin.Select(kv => new XElement("PAIS",
                        new XAttribute("codigo", kv.Key),
                        new XElement("ENTRADAS", kv.Value.Arrivals),
                        new XElement("PERNOCTACIONES", kv.Value.Nights)))),
                new XElement("DIAS", dayElements)));

        var xml = new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
        var fileName = $"ine-eoh-{context.PeriodFrom:yyyy-MM}.xml";

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SpainComplianceRegistration.CountryCode,
            SpainComplianceRegistration.IneEohObligationId,
            Format, fileName, "application/xml; charset=utf-8", xml,
            context.UtcNow, context.PeriodFrom, context.PeriodTo, totalArrivals, true, "generated",
            new Dictionary<string, object?>
            {
                ["orderNumber"] = settings.EstablishmentOrderNumber!.Trim(),
                ["provinceCode"] = settings.ProvinceCode!.Trim(),
                ["arrivals"] = totalArrivals,
                ["overnightStays"] = totalNights,
                ["occupiedRoomDays"] = totalOccupiedRoomDays,
                ["origins"] = byOrigin.Count
            });
    }

    private static IEnumerable<ComplianceStaySnapshot> ActiveStays(ComplianceGenerationContext context)
        => context.Stays.Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                                    && s.ArrivalDate <= context.PeriodTo
                                    && s.DepartureDate > context.PeriodFrom);

    private static int ComputeNightsInPeriod(ComplianceStaySnapshot stay, DateOnly from, DateOnly to)
    {
        var start = stay.ArrivalDate > from ? stay.ArrivalDate : from;
        var endExcl = stay.DepartureDate < to.AddDays(1) ? stay.DepartureDate : to.AddDays(1);
        return Math.Max(0, endExcl.DayNumber - start.DayNumber);
    }
}
