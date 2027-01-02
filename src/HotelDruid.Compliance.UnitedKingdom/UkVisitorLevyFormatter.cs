using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.UnitedKingdom;

/// <summary>
/// Local UK Visitor Levies (Scotland — Visitor Levy (Scotland) Act 2024 e.g. Edinburgh 5% from 24 Jul 2026
/// capped at 5 consecutive nights; Wales — Visitor Accommodation (Register and Levy) Etc. (Wales) Act 2025
/// earliest council adoption April 2027). Backed by dated runtime rate tables in GB.json (status "verify").
/// </summary>
public static class UkVisitorLevyFormatter
{
    public const string Format = "gb-visitor-levy-csv";
    public const string OfficialSpecUrl = "https://www.edinburgh.gov.uk/business/visitor-levy-edinburgh";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.UnitedKingdom?.VisitorLevy;
        var cfgErr = UkComplianceRegistration.ValidateVisitorLevy(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.VisitorLevyObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.UnitedKingdom.VisitorLevy", cfgErr));
        }

        if (context.TaxRateTable is null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.VisitorLevyObligationId,
                "hotel", "system", "Runtime tax rate table", "Compliance.UnitedKingdom.VisitorLevy.LocalAuthorityProfile",
                $"No runtime UK visitor levy rate table loaded for '{settings?.LocalAuthorityProfile}'."));
        }
        else if (ComplianceTaxRateResolver.Resolve(context.TaxRateTable, context.PeriodTo, "standard") is null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.VisitorLevyObligationId,
                "hotel", "system", "Runtime tax rate table", context.TaxRateTable.MunicipalityKey,
                $"No effective visitor levy rate on {context.PeriodTo:yyyy-MM-dd} for '{context.TaxRateTable.MunicipalityKey}' (scheme may not yet be in force on this date)."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.UnitedKingdom!.VisitorLevy!;
        var resolved = ComplianceTaxRateResolver.Resolve(context.TaxRateTable!, context.PeriodTo, "standard")!;

        var stays = context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                        && s.DepartureDate >= context.PeriodFrom && s.DepartureDate <= context.PeriodTo)
            .OrderBy(s => s.DepartureDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("BookingId,DepartureDate,LocalAuthority,RateType,RateAmount,TaxableNights,ExemptNights,LevyDue,Currency");

        var totalTaxable = 0;
        var totalExempt = 0;
        decimal totalLevy = 0m;

        foreach (var stay in stays)
        {
            var rawNights = Math.Max(1, stay.DepartureDate.DayNumber - stay.ArrivalDate.DayNumber);
            var cappedNights = resolved.MaxTaxableNights.HasValue && resolved.MaxTaxableNights.Value > 0
                ? Math.Min(rawNights, resolved.MaxTaxableNights.Value)
                : rawNights;

            var exempt = stay.Guests.Count > 0 && stay.Guests.All(g => UkComplianceFields.GetBag(g, UkComplianceFields.VisitorLevyExemptionCode) is not null);
            var guests = Math.Max(1, stay.Guests.Count > 0 ? stay.Guests.Count : stay.GuestCount);

            int tNights = exempt ? 0 : cappedNights * guests;
            int eNights = exempt ? rawNights * guests : Math.Max(0, (rawNights - cappedNights) * guests);
            totalTaxable += tNights;
            totalExempt += eNights;

            decimal due = 0m;
            if (!exempt)
            {
                if (string.Equals(resolved.RateType, "percentage", StringComparison.OrdinalIgnoreCase))
                {
                    var stayBase = context.Invoices.Where(i => i.BookingId == stay.BookingId).Sum(i => i.NetTotal > 0m ? i.NetTotal : i.GrossTotal);
                    var proportion = rawNights > 0 ? (decimal)cappedNights / rawNights : 1m;
                    due = Math.Round(stayBase * proportion * (resolved.Amount / 100m), 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    due = Math.Round(tNights * resolved.Amount, 2, MidpointRounding.AwayFromZero);
                }
            }
            totalLevy += due;

            sb.AppendLine(string.Join(',',
                stay.BookingId,
                stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                $"\"{settings.LocalAuthorityName!.Trim().Replace("\"", "\"\"")}\"",
                resolved.RateType,
                resolved.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                tNights,
                eNights,
                due.ToString("0.00", CultureInfo.InvariantCulture),
                resolved.Currency));
        }

        var docId = $"gb-visitor-levy-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: UkComplianceRegistration.CountryCode,
            ObligationId: UkComplianceRegistration.VisitorLevyObligationId,
            Format: Format,
            FileName: $"visitor-levy-{settings.LocalAuthorityProfile!.Trim().ToLowerInvariant()}-{context.PeriodFrom:yyyy-MM}.csv",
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
                ["localAuthorityProfile"] = settings.LocalAuthorityProfile,
                ["rateType"] = resolved.RateType,
                ["rateAmount"] = resolved.Amount,
                ["maxTaxableNights"] = resolved.MaxTaxableNights,
                ["rateStatus"] = resolved.Status,
                ["taxableNights"] = totalTaxable,
                ["exemptNights"] = totalExempt,
                ["totalLevy"] = totalLevy,
                ["currency"] = resolved.Currency,
                ["transmissionMode"] = "dry-run"
            });
    }
}
