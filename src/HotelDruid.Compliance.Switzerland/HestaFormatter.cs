using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Switzerland;

/// <summary>
/// Swiss Federal Statistical Office (BFS) HESTA — Beherbergungsstatistik / Statistique de l'hébergement.
/// Monthly XML export for BFS eHESTA (E-Survey) upload or submission to hotelstatistik@bfs.admin.ch.
/// Deadline: by the 10th of the following month.
/// </summary>
public static class HestaFormatter
{
    public const string Format = "ch-bfs-hesta-xml";
    public const string OfficialSpecUrl = "https://www.bfs.admin.ch/bfs/de/home/statistiken/tourismus/erhebungen/hesta.html";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Switzerland?.Hesta;
        var err = SwitzerlandComplianceRegistration.ValidateHesta(settings);
        if (err is not null)
        {
            missing.Add(new(SwitzerlandComplianceRegistration.HestaObligationId, "hotel", "system",
                "BFS HESTA settings", "Compliance.Switzerland.Hesta", err));
            return new(false, missing);
        }

        foreach (var stay in ActiveStays(context))
        {
            foreach (var g in stay.Guests)
            {
                if (string.IsNullOrWhiteSpace(g.Nation))
                {
                    var label = $"{g.FirstName} {g.LastName}".Trim();
                    if (string.IsNullOrWhiteSpace(label)) label = $"Guest {g.ClientId}";
                    missing.Add(new(SwitzerlandComplianceRegistration.HestaObligationId, "guest", g.ClientId, label,
                        "Nation", "Country of residence (ISO-2) is required for BFS HESTA monthly statistics."));
                }
            }
        }

        return new(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid) throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Switzerland!.Hesta!;
        var stays = ActiveStays(context).ToList();
        var daysInPeriod = context.PeriodTo.DayNumber - context.PeriodFrom.DayNumber + 1;

        var byCountry = new Dictionary<string, (int Arrivals, int Nights)>(StringComparer.OrdinalIgnoreCase);
        var totalArrivals = 0;
        var totalNights = 0;

        foreach (var stay in stays)
        {
            var nights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (nights <= 0) continue;
            var arrivedInPeriod = stay.ArrivalDate >= context.PeriodFrom && stay.ArrivalDate <= context.PeriodTo;

            foreach (var g in stay.Guests)
            {
                var country = g.Nation!.Trim().ToUpperInvariant();
                byCountry.TryGetValue(country, out var cur);
                var arr = arrivedInPeriod ? 1 : 0;
                byCountry[country] = (cur.Arrivals + arr, cur.Nights + nights);
                totalArrivals += arr;
                totalNights += nights;
            }
        }

        var occupiedRoomDays = 0;
        for (var d = context.PeriodFrom; d <= context.PeriodTo; d = d.AddDays(1))
        {
            occupiedRoomDays += stays
                .Where(s => s.ArrivalDate <= d && s.DepartureDate > d)
                .Select(s => string.IsNullOrWhiteSpace(s.RoomId) ? s.BookingId : s.RoomId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        }

        var root = new XElement("hestaReport",
            new XAttribute("schema", Format),
            new XElement("header",
                new XElement("burNumber", settings.BurNumber!.Trim()),
                new XElement("establishmentName", settings.EstablishmentName!.Trim()),
                string.IsNullOrWhiteSpace(settings.CantonCode) ? null : new XElement("canton", settings.CantonCode.Trim().ToUpperInvariant()),
                new XElement("referenceMonth", context.PeriodFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
                new XElement("openDays", daysInPeriod),
                new XElement("availableRooms", settings.AvailableRooms),
                new XElement("availableBeds", settings.AvailableBeds),
                new XElement("occupiedRoomDays", occupiedRoomDays)),
            new XElement("totals",
                new XElement("arrivals", totalArrivals),
                new XElement("overnightStays", totalNights)),
            new XElement("byCountryOfResidence",
                byCountry.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv =>
                    new XElement("origin",
                        new XAttribute("countryCode", kv.Key),
                        new XElement("arrivals", kv.Value.Arrivals),
                        new XElement("overnightStays", kv.Value.Nights)))));

        var xml = new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
        var fileName = $"bfs-hesta-{context.PeriodFrom:yyyy-MM}.xml";

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SwitzerlandComplianceRegistration.CountryCode,
            SwitzerlandComplianceRegistration.HestaObligationId,
            Format, fileName, "application/xml; charset=utf-8", xml,
            context.UtcNow, context.PeriodFrom, context.PeriodTo, totalArrivals, true, "generated",
            new Dictionary<string, object?>
            {
                ["burNumber"] = settings.BurNumber!.Trim(),
                ["referenceMonth"] = context.PeriodFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                ["arrivals"] = totalArrivals,
                ["overnightStays"] = totalNights,
                ["occupiedRoomDays"] = occupiedRoomDays,
                ["countries"] = byCountry.Count
            });
    }

    private static IEnumerable<ComplianceStaySnapshot> ActiveStays(ComplianceGenerationContext context)
        => context.Stays.Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                                    && s.ArrivalDate <= context.PeriodTo
                                    && s.DepartureDate > context.PeriodFrom);

    private static int ComputeNightsInPeriod(ComplianceStaySnapshot stay, DateOnly from, DateOnly to)
    {
        var start = stay.ArrivalDate > from ? stay.ArrivalDate : from;
        var end = stay.DepartureDate < to.AddDays(1) ? stay.DepartureDate : to.AddDays(1);
        return Math.Max(0, end.DayNumber - start.DayNumber);
    }
}
