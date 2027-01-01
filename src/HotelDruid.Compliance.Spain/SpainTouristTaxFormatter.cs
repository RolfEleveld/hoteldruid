using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

/// <summary>
/// Spanish regional tourist tax periodic CSV return built on HotelDruid's CityTaxTotal data.
/// Supports Catalonia IEET (Modelo 950, semi-annual, 7-night cap, optional Barcelona surcharge),
/// Balearic Islands ITS (Modelo 710/717), and custom regional/municipal statutes.
/// </summary>
public static class SpainTouristTaxFormatter
{
    public const string Format = "es-tourist-tax-periodic-csv";
    public const string CataloniaIeetSpecUrl = "https://atc.gencat.cat/ca/tributs/ieet/tramit-ieet";
    public const string BalearicItsSpecUrl = "https://www.atib.es/";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Spain?.TouristTax;
        var cfgErr = SpainComplianceRegistration.ValidateTouristTax(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TouristTaxObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.TouristTax", cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.TouristTaxObligationId,
                "period", "period", "Reporting period", "PeriodTo", "PeriodTo must be on or after PeriodFrom."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.TouristTax!;
        var profile = (settings.RegionProfile ?? "catalonia-ieet").Trim().ToLowerInvariant();
        var maxNights = settings.MaxTaxableNightsPerStay is > 0 ? settings.MaxTaxableNightsPerStay.Value : int.MaxValue;
        var currency = context.Configuration.DefaultCurrency ?? "EUR";

        var sb = new StringBuilder();
        sb.Append("booking_id,arrival,departure,nights_in_period,guests,taxable_person_nights,exempt_person_nights,capped_person_nights,exemption_codes,tourist_tax_amount,currency,region_profile,rtc_registry,municipality\n");

        var stays = GetStaysInPeriod(context).ToList();
        var totalTaxable = 0;
        var totalExempt = 0;
        var totalCapped = 0;
        var totalAmount = 0m;
        var count = 0;

        foreach (var stay in stays)
        {
            var nights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (nights <= 0) continue;
            count++;

            var billableNights = Math.Min(nights, maxNights);
            var cappedNightsPerGuest = Math.Max(0, nights - billableNights);
            var (taxable, exempt, capped, codes) = SplitNights(stay, billableNights, cappedNightsPerGuest);
            totalTaxable += taxable;
            totalExempt += exempt;
            totalCapped += capped;
            totalAmount += stay.CityTaxTotal;

            sb.Append(Csv(stay.BookingId)).Append(',')
              .Append(stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
              .Append(stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
              .Append(nights.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(Math.Max(stay.Guests.Count, stay.GuestCount).ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(taxable.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(exempt.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(capped.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(Csv(string.Join(';', codes.Distinct(StringComparer.OrdinalIgnoreCase)))).Append(',')
              .Append(stay.CityTaxTotal.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
              .Append(Csv(currency)).Append(',')
              .Append(Csv(profile)).Append(',')
              .Append(Csv(settings.TourismRegistryNumber ?? "")).Append(',')
              .Append(Csv(settings.MunicipalityName!.Trim())).Append('\n');
        }

        var fileName = $"tasa-turistica-{profile}-{context.PeriodFrom:yyyy-MM-dd}-to-{context.PeriodTo:yyyy-MM-dd}.csv";
        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SpainComplianceRegistration.CountryCode,
            SpainComplianceRegistration.TouristTaxObligationId,
            Format, fileName, "text/csv; charset=utf-8", sb.ToString(),
            context.UtcNow, context.PeriodFrom, context.PeriodTo, count, true, "generated",
            new Dictionary<string, object?>
            {
                ["regionProfile"] = profile,
                ["municipality"] = settings.MunicipalityName!.Trim(),
                ["tourismRegistryNumber"] = settings.TourismRegistryNumber,
                ["stays"] = count,
                ["taxablePersonNights"] = totalTaxable,
                ["exemptPersonNights"] = totalExempt,
                ["cappedPersonNights"] = totalCapped,
                ["totalTouristTax"] = Math.Round(totalAmount, 2),
                ["currency"] = currency
            });
    }

    internal static IEnumerable<ComplianceStaySnapshot> GetStaysInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate <= context.PeriodTo
                        && s.DepartureDate > context.PeriodFrom)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    internal static int ComputeNightsInPeriod(ComplianceStaySnapshot stay, DateOnly from, DateOnly to)
    {
        var start = stay.ArrivalDate > from ? stay.ArrivalDate : from;
        var endExcl = stay.DepartureDate < to.AddDays(1) ? stay.DepartureDate : to.AddDays(1);
        return Math.Max(0, endExcl.DayNumber - start.DayNumber);
    }

    private static (int Taxable, int Exempt, int Capped, List<string> Codes) SplitNights(
        ComplianceStaySnapshot stay, int billableNights, int cappedPerGuest)
    {
        if (stay.Guests.Count == 0)
        {
            var gCount = Math.Max(1, stay.GuestCount);
            return (billableNights * gCount, 0, cappedPerGuest * gCount, []);
        }

        var taxable = 0;
        var exempt = 0;
        var capped = 0;
        var codes = new List<string>();
        foreach (var g in stay.Guests)
        {
            var ex = SpainComplianceFields.GetBag(g, SpainComplianceFields.TouristTaxExemptionCode);
            if (ex is not null)
            {
                exempt += billableNights + cappedPerGuest;
                codes.Add(ex.ToUpperInvariant());
            }
            else
            {
                taxable += billableNights;
                capped += cappedPerGuest;
            }
        }
        return (taxable, exempt, capped, codes);
    }

    private static string Csv(string value)
        => value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
}
