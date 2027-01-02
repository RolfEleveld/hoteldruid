using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

/// <summary>
/// Monthly Statistik Austria Beherbergungsstatistik XML (Tourismus-Statistik-Verordnung 2002),
/// submitted via municipality / eQuest-Web.
/// </summary>
public static class BeherbergungsstatistikAtFormatter
{
    public const string Format = "at-statistik-beherbergung-xml";
    public const string OfficialSpecUrl = "https://www.statistik.at/ueber-uns/erhebungen/bund-laender-gemeinden/beherbergungsstatistik-gemeinden";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Austria?.Beherbergungsstatistik;
        var cfgErr = AustriaComplianceRegistration.ValidateBeherbergungsstatistik(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.BeherbergungsstatistikObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.Beherbergungsstatistik", cfgErr));
        }

        foreach (var stay in OverlappingStays(context))
        {
            foreach (var g in stay.Guests)
            {
                if (string.IsNullOrWhiteSpace(g.Nation) && string.IsNullOrWhiteSpace(g.Nationality))
                {
                    missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.BeherbergungsstatistikObligationId,
                        "guest", g.ClientId, $"{g.FirstName} {g.LastName}".Trim(), "Nation",
                        "Missing guest country of residence (Herkunftsland) for Statistik Austria Beherbergungsstatistik."));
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

        var settings = context.Configuration.Compliance!.Austria!.Beherbergungsstatistik!;
        var byCountry = new Dictionary<string, (int Arrivals, int Nights)>(StringComparer.OrdinalIgnoreCase);

        foreach (var stay in OverlappingStays(context))
        {
            var overlapStart = stay.ArrivalDate > context.PeriodFrom ? stay.ArrivalDate : context.PeriodFrom;
            var overlapEnd = stay.DepartureDate < context.PeriodTo.AddDays(1) ? stay.DepartureDate : context.PeriodTo.AddDays(1);
            var nightsInPeriod = Math.Max(0, overlapEnd.DayNumber - overlapStart.DayNumber);
            var arrivedInPeriod = stay.ArrivalDate >= context.PeriodFrom && stay.ArrivalDate <= context.PeriodTo;

            if (stay.Guests.Count > 0)
            {
                foreach (var g in stay.Guests)
                {
                    var country = (g.Nation ?? g.Nationality ?? "AT").Trim().ToUpperInvariant();
                    var cur = byCountry.GetValueOrDefault(country);
                    byCountry[country] = (cur.Arrivals + (arrivedInPeriod ? 1 : 0), cur.Nights + nightsInPeriod);
                }
            }
            else if (stay.GuestCount > 0)
            {
                var cur = byCountry.GetValueOrDefault("AT");
                byCountry["AT"] = (cur.Arrivals + (arrivedInPeriod ? stay.GuestCount : 0), cur.Nights + (nightsInPeriod * stay.GuestCount));
            }
        }

        var totalArrivals = byCountry.Values.Sum(v => v.Arrivals);
        var totalNights = byCountry.Values.Sum(v => v.Nights);

        var xdoc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("BeherbergungsstatistikAT",
                new XAttribute("gemeindekennzahl", settings.MunicipalityCode!.Trim()),
                new XAttribute("betriebsnummer", settings.EstablishmentCode!.Trim()),
                new XAttribute("berichtsmonat", context.PeriodFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
                new XAttribute("zimmer", settings.AvailableRooms),
                new XAttribute("betten", settings.AvailableBeds),
                new XElement("Gesamt",
                    new XElement("Ankuenfte", totalArrivals),
                    new XElement("Naechtigungen", totalNights)),
                new XElement("Herkunftslaender",
                    byCountry.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
                        new XElement("Land",
                            new XAttribute("code", kv.Key),
                            new XElement("Ankuenfte", kv.Value.Arrivals),
                            new XElement("Naechtigungen", kv.Value.Nights))))));

        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString();
        var docId = $"at-statistik-{context.PeriodFrom:yyyyMM}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: AustriaComplianceRegistration.CountryCode,
            ObligationId: AustriaComplianceRegistration.BeherbergungsstatistikObligationId,
            Format: Format,
            FileName: $"statistik-at-beherbergung-{context.PeriodFrom:yyyy-MM}.xml",
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: byCountry.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["municipalityCode"] = settings.MunicipalityCode!.Trim(),
                ["establishmentCode"] = settings.EstablishmentCode!.Trim(),
                ["totalArrivals"] = totalArrivals,
                ["totalOvernightStays"] = totalNights,
                ["originCountries"] = byCountry.Count,
                ["transmissionMode"] = "dry-run"
            });
    }

    private static IEnumerable<ComplianceStaySnapshot> OverlappingStays(ComplianceGenerationContext context)
        => context.Stays.Where(s =>
            !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)
            && s.ArrivalDate <= context.PeriodTo
            && s.DepartureDate > context.PeriodFrom);
}
