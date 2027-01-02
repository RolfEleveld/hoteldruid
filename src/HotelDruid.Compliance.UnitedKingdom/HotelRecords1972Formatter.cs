using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.UnitedKingdom;

/// <summary>
/// Immigration (Hotel Records) Order 1972 (SI 1972/1689):
/// - Every guest aged 16 or over: full name and nationality on arrival.
/// - Non-British / non-Irish guests aged 16 or over: passport/registration number, place of issue, and next destination.
/// - Retained for 12 months from arrival for police/immigration inspection.
/// </summary>
public static class HotelRecords1972Formatter
{
    public const string Format = "gb-hotel-records-1972-xml";
    public const string OfficialSpecUrl = "https://www.legislation.gov.uk/uksi/1972/1689/made";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.UnitedKingdom?.HotelRecords1972;
        var cfgErr = UkComplianceRegistration.ValidateHotelRecords(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.HotelRecordsObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.UnitedKingdom.HotelRecords1972", cfgErr));
        }

        foreach (var stay in GetArrivalsInPeriod(context))
        {
            foreach (var g in stay.Guests)
            {
                var label = $"{g.FirstName} {g.LastName}".Trim();
                if (string.IsNullOrWhiteSpace(label)) label = $"Guest {g.ClientId}";
                void Add(string field, string msg) => missing.Add(new ComplianceMissingItem(
                    UkComplianceRegistration.HotelRecordsObligationId, "guest", g.ClientId, label, field, msg));

                if (!g.DateOfBirth.HasValue)
                {
                    Add("DateOfBirth", "Missing date of birth to determine age 16+ threshold (SI 1972/1689).");
                    continue;
                }

                var age = ComputeAge(DateOnly.FromDateTime(g.DateOfBirth.Value), stay.ArrivalDate);
                if (age < 16) continue;

                if (string.IsNullOrWhiteSpace(g.LastName)) Add("LastName", "Missing surname for guest aged 16+.");
                if (string.IsNullOrWhiteSpace(g.FirstName)) Add("FirstName", "Missing forename for guest aged 16+.");
                if (string.IsNullOrWhiteSpace(g.Nationality)) Add("Nationality", "Missing nationality for guest aged 16+.");

                if (!string.IsNullOrWhiteSpace(g.Nationality) && !UkComplianceFields.IsBritishOrIrish(g.Nationality))
                {
                    if (string.IsNullOrWhiteSpace(g.DocumentNumber))
                        Add("DocumentNumber", "Non-British/non-Irish guest aged 16+ requires passport/ID number (SI 1972/1689 Art. 4(2)).");
                    if (string.IsNullOrWhiteSpace(g.DocumentCity) && string.IsNullOrWhiteSpace(g.DocumentNation))
                        Add("DocumentCity", "Non-British/non-Irish guest aged 16+ requires passport place of issue.");
                    if (UkComplianceFields.GetBag(g, UkComplianceFields.NextDestination) is null)
                        Add(UkComplianceFields.NextDestination, "Non-British/non-Irish guest aged 16+ requires next destination (SI 1972/1689 Art. 4(2)(b)).");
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

        var settings = context.Configuration.Compliance!.UnitedKingdom!.HotelRecords1972!;
        var entries = new List<XElement>();
        var foreignCount = 0;

        foreach (var stay in GetArrivalsInPeriod(context))
        {
            foreach (var g in stay.Guests)
            {
                var age = ComputeAge(DateOnly.FromDateTime(g.DateOfBirth!.Value), stay.ArrivalDate);
                if (age < 16) continue;

                var isForeign = !UkComplianceFields.IsBritishOrIrish(g.Nationality);
                if (isForeign) foreignCount++;

                entries.Add(new XElement("GuestRecord",
                    new XAttribute("bookingId", stay.BookingId),
                    new XAttribute("arrivalDate", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XAttribute("departureDate", stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XAttribute("nonBritishOrIrish", isForeign ? "true" : "false"),
                    new XElement("FullName", $"{g.FirstName!.Trim()} {g.LastName!.Trim()}"),
                    new XElement("Nationality", g.Nationality!.Trim().ToUpperInvariant()),
                    !isForeign ? null : new XElement("PassportNumber", g.DocumentNumber!.Trim()),
                    !isForeign ? null : new XElement("PassportPlaceOfIssue", (g.DocumentCity ?? g.DocumentNation)!.Trim()),
                    !isForeign ? null : new XElement("NextDestination", UkComplianceFields.GetBag(g, UkComplianceFields.NextDestination)!)));
            }
        }

        var xdoc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("HotelRecords1972",
                new XAttribute("order", "SI 1972/1689"),
                new XAttribute("premisesName", settings.PremisesName!.Trim()),
                new XAttribute("retentionMonths", "12"),
                entries));

        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString();
        var docId = $"gb-hotel-records-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: UkComplianceRegistration.CountryCode,
            ObligationId: UkComplianceRegistration.HotelRecordsObligationId,
            Format: Format,
            FileName: $"hotel-records-1972-{context.PeriodFrom:yyyy-MM-dd}.xml",
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: entries.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["premisesName"] = settings.PremisesName!.Trim(),
                ["recordedGuests16Plus"] = entries.Count,
                ["nonBritishOrIrishGuests"] = foreignCount,
                ["retentionMonths"] = 12,
                ["transmissionMode"] = "dry-run"
            });
    }

    private static int ComputeAge(DateOnly dob, DateOnly asOf)
    {
        var age = asOf.Year - dob.Year;
        if (asOf < dob.AddYears(age)) age--;
        return age;
    }

    private static IEnumerable<ComplianceStaySnapshot> GetArrivalsInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate >= context.PeriodFrom && s.ArrivalDate <= context.PeriodTo)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);
}
