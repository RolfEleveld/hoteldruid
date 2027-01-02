using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Switzerland;

/// <summary>
/// Swiss cantonal and municipal Kurtaxe / Beherbergungsabgabe / Taxe de séjour CSV return.
/// Rates are resolved exclusively from the hotel's runtime date-effective rate table (ComplianceSeedRates/CH.json -> IKeyValueStore),
/// never hardcoded in code, so historical periods always retain the rate effective on their stay date.
/// </summary>
public static class SwitzerlandKurtaxeFormatter
{
    public const string Format = "ch-kurtaxe-csv";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Switzerland?.Kurtaxe;
        var err = SwitzerlandComplianceRegistration.ValidateKurtaxe(settings);
        if (err is not null)
        {
            missing.Add(new(SwitzerlandComplianceRegistration.KurtaxeObligationId, "hotel", "system",
                "Swiss Kurtaxe settings", "Compliance.Switzerland.Kurtaxe", err));
            return new(false, missing);
        }

        if (context.TaxRateTable is null)
        {
            missing.Add(new(SwitzerlandComplianceRegistration.KurtaxeObligationId, "hotel", "system",
                "Runtime tax rate table", "Compliance.Switzerland.Kurtaxe.MunicipalityProfile",
                $"No runtime tax rate table found for CH/{settings!.MunicipalityProfile}. Configure or import a rate table first."));
        }

        return new(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid) throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Switzerland!.Kurtaxe!;
        var table = context.TaxRateTable!;
        var category = string.IsNullOrWhiteSpace(settings.EstablishmentCategory) ? "hotel" : settings.EstablishmentCategory.Trim();
        var stays = GetStaysInPeriod(context).ToList();

        var sb = new StringBuilder();
        sb.Append("booking_id,arrival_date,departure_date,nights_in_period,guests,taxable_person_nights,exempt_person_nights,rate_per_night,tax_amount,currency,municipality_profile,rate_effective_from\n");

        var count = 0;
        var totalTaxable = 0;
        var totalExempt = 0;
        var totalAmount = 0m;

        foreach (var stay in stays)
        {
            var nights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (nights <= 0) continue;

            var resolved = ComplianceTaxRateResolver.Resolve(table, stay.ArrivalDate, category);
            var rate = resolved?.Amount ?? 0m;
            var maxNights = resolved?.MaxTaxableNights;
            var effectiveNights = maxNights is int cap && cap > 0 ? Math.Min(nights, cap) : nights;

            var guestCount = Math.Max(stay.Guests.Count, stay.GuestCount);
            var exemptGuests = stay.Guests.Count(g =>
                g.ComplianceFields.TryGetValue(SwitzerlandComplianceFields.KeyKurtaxeExemption, out var ex)
                && !string.IsNullOrWhiteSpace(ex));
            var taxableGuests = Math.Max(0, guestCount - exemptGuests);

            var taxablePersonNights = taxableGuests * effectiveNights;
            var exemptPersonNights = exemptGuests * nights;
            var amount = stay.CityTaxTotal > 0m ? stay.CityTaxTotal : Math.Round(taxablePersonNights * rate, 2);

            totalTaxable += taxablePersonNights;
            totalExempt += exemptPersonNights;
            totalAmount += amount;
            count++;

            sb.Append(Csv(stay.BookingId)).Append(',')
              .Append(stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
              .Append(stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
              .Append(nights).Append(',')
              .Append(guestCount).Append(',')
              .Append(taxablePersonNights).Append(',')
              .Append(exemptPersonNights).Append(',')
              .Append(rate.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
              .Append(amount.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
              .Append(Csv(table.Currency)).Append(',')
              .Append(Csv(table.MunicipalityKey)).Append(',')
              .Append(resolved?.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "").Append('\n');
        }

        var fileName = $"kurtaxe-{table.MunicipalityKey}-{context.PeriodFrom:yyyy-MM-dd}-to-{context.PeriodTo:yyyy-MM-dd}.csv";
        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SwitzerlandComplianceRegistration.CountryCode,
            SwitzerlandComplianceRegistration.KurtaxeObligationId,
            Format, fileName, "text/csv; charset=utf-8", sb.ToString(),
            context.UtcNow, context.PeriodFrom, context.PeriodTo, count, true, "generated",
            new Dictionary<string, object?>
            {
                ["municipalityProfile"] = table.MunicipalityKey,
                ["municipalityName"] = settings.MunicipalityName!.Trim(),
                ["rateTableStatus"] = table.Status,
                ["stays"] = count,
                ["taxablePersonNights"] = totalTaxable,
                ["exemptPersonNights"] = totalExempt,
                ["totalKurtaxe"] = Math.Round(totalAmount, 2),
                ["currency"] = table.Currency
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
        var end = stay.DepartureDate < to.AddDays(1) ? stay.DepartureDate : to.AddDays(1);
        return Math.Max(0, end.DayNumber - start.DayNumber);
    }

    private static string Csv(string? v)
    {
        if (string.IsNullOrEmpty(v)) return "";
        if (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
            return "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return v;
    }
}
