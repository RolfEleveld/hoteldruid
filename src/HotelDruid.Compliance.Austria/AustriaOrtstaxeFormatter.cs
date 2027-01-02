using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

/// <summary>
/// Generates periodic Austrian Ortstaxe / Aufenthaltsabgabe / Nächtigungsabgabe CSV
/// backed by dated runtime rate tables (AT.json: vienna, tyrol-innsbruck, salzburg, etc.).
/// </summary>
public static class AustriaOrtstaxeFormatter
{
    public const string Format = "at-ortstaxe-csv";
    public const string OfficialSpecUrl = "https://www.wien.gv.at/pdf/ma06/ortstaxe-faq.pdf";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Austria?.Ortstaxe;
        var cfgErr = AustriaComplianceRegistration.ValidateOrtstaxe(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.OrtstaxeObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.Ortstaxe", cfgErr));
        }

        if (context.TaxRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.OrtstaxeObligationId,
                "hotel", "system", "Runtime tax rate table", "Compliance.Austria.Ortstaxe.MunicipalityProfile",
                $"No runtime Ortstaxe rate table loaded for profile '{settings?.MunicipalityProfile}'."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.TaxRateTable, context.PeriodTo, "standard") is null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.OrtstaxeObligationId,
                "hotel", "system", "Runtime tax rate table", context.TaxRateTable.MunicipalityKey,
                $"No effective Ortstaxe rate on {context.PeriodTo:yyyy-MM-dd} for '{context.TaxRateTable.MunicipalityKey}'."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Austria!.Ortstaxe!;
        var resolved = ComplianceTaxRateResolver.Resolve(context.TaxRateTable!, context.PeriodTo, "standard")!;

        var stays = context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                        && s.DepartureDate >= context.PeriodFrom && s.DepartureDate <= context.PeriodTo)
            .OrderBy(s => s.DepartureDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("BookingId,DepartureDate,Municipality,RateType,RateAmount,TaxablePersonNights,ExemptPersonNights,OrtstaxeDue,Currency");

        var totalTaxableNights = 0;
        var totalExemptNights = 0;
        decimal totalDue = 0m;

        foreach (var stay in stays)
        {
            var nights = Math.Max(1, stay.DepartureDate.DayNumber - stay.ArrivalDate.DayNumber);
            var taxableGuests = 0;
            var exemptGuests = 0;
            if (stay.Guests.Count > 0)
            {
                foreach (var g in stay.Guests)
                {
                    if (AustriaComplianceFields.GetBag(g, AustriaComplianceFields.OrtstaxeExemptionCode) is not null)
                        exemptGuests++;
                    else
                        taxableGuests++;
                }
            }
            else
            {
                taxableGuests = Math.Max(1, stay.GuestCount);
            }

            var tNights = taxableGuests * nights;
            var eNights = exemptGuests * nights;
            totalTaxableNights += tNights;
            totalExemptNights += eNights;

            decimal due;
            if (string.Equals(resolved.RateType, "percentage", StringComparison.OrdinalIgnoreCase))
            {
                var stayBase = context.Invoices.Where(i => i.BookingId == stay.BookingId).Sum(i => i.NetTotal > 0m ? i.NetTotal : i.GrossTotal);
                due = Math.Round(stayBase * (resolved.Amount / 100m), 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                due = Math.Round(tNights * resolved.Amount, 2, MidpointRounding.AwayFromZero);
            }
            if (stay.CityTaxTotal > 0m && due == 0m)
                due = stay.CityTaxTotal;
            totalDue += due;

            sb.AppendLine(string.Join(',',
                stay.BookingId,
                stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                $"\"{settings.MunicipalityName!.Trim().Replace("\"", "\"\"")}\"",
                resolved.RateType,
                resolved.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                tNights,
                eNights,
                due.ToString("0.00", CultureInfo.InvariantCulture),
                resolved.Currency));
        }

        var docId = $"at-ortstaxe-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: AustriaComplianceRegistration.CountryCode,
            ObligationId: AustriaComplianceRegistration.OrtstaxeObligationId,
            Format: Format,
            FileName: $"ortstaxe-at-{settings.MunicipalityProfile!.Trim().ToLowerInvariant()}-{context.PeriodFrom:yyyy-MM}.csv",
            ContentType: "text/csv; charset=utf-8",
            Content: sb.ToString(),
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: stays.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["municipalityProfile"] = settings.MunicipalityProfile,
                ["rateType"] = resolved.RateType,
                ["rateAmount"] = resolved.Amount,
                ["rateStatus"] = resolved.Status,
                ["taxablePersonNights"] = totalTaxableNights,
                ["exemptPersonNights"] = totalExemptNights,
                ["totalOrtstaxe"] = totalDue,
                ["currency"] = resolved.Currency,
                ["transmissionMode"] = "dry-run"
            });
    }
}
