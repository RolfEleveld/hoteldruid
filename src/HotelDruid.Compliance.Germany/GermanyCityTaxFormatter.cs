using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// Generates periodic German municipal accommodation tax returns
/// (Übernachtungssteuer / Bettensteuer / Kultur- und Tourismustaxe / Kurtaxe)
/// built on HotelDruid's existing CityTaxTotal ledger/billing data.
/// Supports municipal profiles: Berlin (7.5%, quarterly due 10th), Hamburg KTT (quarterly due 15th),
/// custom municipal, and spa Kurtaxe. Note: Bavaria/Munich prohibits municipal Bettensteuer (Art. 3 Abs. 3 BayKAG).
/// </summary>
public static class GermanyCityTaxFormatter
{
    public const string BerlinSpecUrl = "https://www.berlin.de/sen/finanzen/steuern/informationen-fuer-steuerzahler-/faq-steuern/artikel.57911.php";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Germany?.CityTax;
        var cfgErr = GermanyComplianceRegistration.ValidateCityTax(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.CityTaxObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Germany.CityTax", cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.CityTaxObligationId,
                "period", "period", "Reporting period", "PeriodTo", "PeriodTo must be on or after PeriodFrom."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Germany!.CityTax!;
        var profile = (settings.MunicipalityProfile ?? "berlin").Trim().ToLowerInvariant();
        var stays = GetStaysInPeriod(context).ToList();
        var invoiceByBooking = context.Invoices
            .Where(i => !string.IsNullOrWhiteSpace(i.BookingId))
            .GroupBy(i => i.BookingId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.CityTaxTotal), StringComparer.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        sb.Append("BookingId,ArrivalDate,DepartureDate,NightsInPeriod,Guests,TaxableNights,ExemptNights,ExemptionCodes,CityTaxCollected,Currency").Append("\r\n");

        var totalTaxableNights = 0;
        var totalExemptNights = 0;
        decimal totalCollected = 0m;
        var exemptionsByCode = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var currency = context.Configuration.DefaultCurrency ?? "EUR";
        var includedStays = 0;

        foreach (var stay in stays)
        {
            var nights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (nights <= 0)
                continue;

            includedStays++;
            var (taxable, exempt, codes) = SplitTaxableAndExemptNights(stay, nights, exemptionsByCode);
            var collected = stay.CityTaxTotal > 0
                ? stay.CityTaxTotal
                : (invoiceByBooking.TryGetValue(stay.BookingId, out var invTax) ? invTax : 0m);

            totalTaxableNights += taxable;
            totalExemptNights += exempt;
            totalCollected += collected;

            sb.Append(string.Join(",",
                Csv(stay.BookingId),
                stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                nights.ToString(CultureInfo.InvariantCulture),
                Math.Max(1, stay.Guests.Count > 0 ? stay.Guests.Count : stay.GuestCount).ToString(CultureInfo.InvariantCulture),
                taxable.ToString(CultureInfo.InvariantCulture),
                exempt.ToString(CultureInfo.InvariantCulture),
                Csv(string.Join(";", codes)),
                collected.ToString("0.00", CultureInfo.InvariantCulture),
                Csv(currency))).Append("\r\n");
        }

        var docId = $"de-citytax-{profile}-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"uebernachtungssteuer-{profile}-{context.PeriodFrom:yyyy-MM-dd}_to_{context.PeriodTo:yyyy-MM-dd}.csv";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: GermanyComplianceRegistration.CountryCode,
            ObligationId: GermanyComplianceRegistration.CityTaxObligationId,
            Format: "de-city-tax-periodic-csv",
            FileName: fileName,
            ContentType: "text/csv; charset=utf-8",
            Content: sb.ToString(),
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: includedStays,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["municipalityProfile"] = profile,
                ["municipalityName"] = settings.MunicipalityName!.Trim(),
                ["taxNumber"] = settings.TaxNumber!.Trim(),
                ["reportingPeriod"] = (settings.ReportingPeriod ?? "quarterly").Trim().ToLowerInvariant(),
                ["taxRatePercent"] = settings.TaxRatePercent ?? (profile == "berlin" ? 7.5m : null),
                ["staysCount"] = includedStays,
                ["totalTaxableNights"] = totalTaxableNights,
                ["totalExemptNights"] = totalExemptNights,
                ["totalCityTaxCollected"] = Math.Round(totalCollected, 2),
                ["currency"] = currency,
                ["exemptionsByCode"] = exemptionsByCode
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
        var endExclusive = stay.DepartureDate < to.AddDays(1) ? stay.DepartureDate : to.AddDays(1);
        return Math.Max(0, endExclusive.DayNumber - start.DayNumber);
    }

    private static (int Taxable, int Exempt, List<string> Codes) SplitTaxableAndExemptNights(
        ComplianceStaySnapshot stay,
        int nights,
        SortedDictionary<string, int> exemptionsByCode)
    {
        if (stay.Guests.Count == 0)
            return (nights * Math.Max(1, stay.GuestCount), 0, new List<string>());

        var taxable = 0;
        var exempt = 0;
        var codes = new List<string>();
        foreach (var guest in stay.Guests)
        {
            var exemption = GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.CityTaxExemptionCode);
            if (exemption is not null)
            {
                exempt += nights;
                var code = exemption.ToUpperInvariant();
                codes.Add(code);
                exemptionsByCode[code] = exemptionsByCode.GetValueOrDefault(code) + nights;
            }
            else
            {
                taxable += nights;
            }
        }
        return (taxable, exempt, codes);
    }

    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }
}
