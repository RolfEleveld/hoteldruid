using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

/// <summary>
/// Generates Austrian Gästeverzeichnis / Meldeschein XML per Meldegesetz 1991 (§§ 5, 10 MeldeG).
/// Supports individual guest sheets and collective Reisegruppen sheets (§ 10 Abs. 1a MeldeG).
/// Non-Austrian guests require travel document details (§ 10 Abs. 2 MeldeG). 7-year retention (§ 10 Abs. 5 MeldeG).
/// </summary>
public static class GaesteverzeichnisFormatter
{
    public const string Format = "at-gaesteverzeichnis-xml";
    public const string OfficialSpecUrl = "https://www.usp.gv.at/brancheninformationen/gastronomie-und-tourismus/gaesteverzeichnis.html";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Austria?.Gaesteverzeichnis;
        var cfgErr = AustriaComplianceRegistration.ValidateGaesteverzeichnis(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.GaesteverzeichnisObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Austria.Gaesteverzeichnis", cfgErr));
        }

        foreach (var stay in GetArrivalsInPeriod(context))
        {
            if (stay.Guests.Count == 0)
            {
                missing.Add(new ComplianceMissingItem(AustriaComplianceRegistration.GaesteverzeichnisObligationId,
                    "stay", stay.BookingId, $"Booking {stay.BookingId}", "Guests",
                    "Booking has no assigned guest profile for Austrian Gästeverzeichnis."));
                continue;
            }

            foreach (var g in stay.Guests)
            {
                var label = string.Join(' ', new[] { g.FirstName, g.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (string.IsNullOrWhiteSpace(label)) label = $"Guest {g.ClientId}";
                void Add(string field, string msg) => missing.Add(new ComplianceMissingItem(
                    AustriaComplianceRegistration.GaesteverzeichnisObligationId, "guest", g.ClientId, label, field, msg));

                if (string.IsNullOrWhiteSpace(g.LastName)) Add("LastName", "Missing family name (Familienname).");
                if (string.IsNullOrWhiteSpace(g.FirstName)) Add("FirstName", "Missing given name (Vorname).");
                if (!g.DateOfBirth.HasValue) Add("DateOfBirth", "Missing date of birth (Geburtsdatum).");
                if (string.IsNullOrWhiteSpace(g.Nationality)) Add("Nationality", "Missing nationality (Staatsangehörigkeit).");
                if (string.IsNullOrWhiteSpace(g.Nation)) Add("Nation", "Missing country of residence (Wohnsitzstaat).");

                var isAustrian = string.Equals(g.Nationality?.Trim(), "AT", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g.Nationality?.Trim(), "AUT", StringComparison.OrdinalIgnoreCase);
                if (!isAustrian && string.IsNullOrWhiteSpace(g.DocumentNumber))
                    Add("DocumentNumber", "Non-Austrian guests require a travel document number (§ 10 Abs. 2 MeldeG).");
                if (!isAustrian && string.IsNullOrWhiteSpace(g.DocumentType))
                    Add("DocumentType", "Non-Austrian guests require a travel document type (§ 10 Abs. 2 MeldeG).");
            }
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Austria!.Gaesteverzeichnis!;
        var stays = GetArrivalsInPeriod(context).ToList();
        var entries = new List<XElement>();
        var totalGuests = 0;
        var collectiveSheets = 0;

        foreach (var stay in stays)
        {
            var isCollective = stay.Guests.Count > 1
                && stay.Guests.Any(g => string.Equals(AustriaComplianceFields.GetBag(g, AustriaComplianceFields.GroupLeaderFlag), "true", StringComparison.OrdinalIgnoreCase));
            if (isCollective) collectiveSheets++;

            var groupEl = new XElement(isCollective ? "Reisegruppe" : "Gaesteblatt",
                new XAttribute("bookingId", stay.BookingId),
                new XAttribute("ankunft", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XAttribute("abreise", stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

            foreach (var g in stay.Guests)
            {
                totalGuests++;
                groupEl.Add(new XElement("Gast",
                    new XAttribute("clientId", g.ClientId),
                    new XElement("Familienname", g.LastName!.Trim()),
                    new XElement("Vorname", g.FirstName!.Trim()),
                    new XElement("Geburtsdatum", g.DateOfBirth!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("Staatsangehoerigkeit", g.Nationality!.Trim().ToUpperInvariant()),
                    new XElement("Wohnsitzstaat", g.Nation!.Trim().ToUpperInvariant()),
                    string.IsNullOrWhiteSpace(g.City) ? null : new XElement("Wohnsitzort", g.City.Trim()),
                    string.IsNullOrWhiteSpace(g.DocumentNumber) ? null : new XElement("Reisedokument",
                        string.IsNullOrWhiteSpace(g.DocumentType) ? null : new XElement("Art", g.DocumentType.Trim()),
                        new XElement("Nummer", g.DocumentNumber.Trim()),
                        string.IsNullOrWhiteSpace(g.DocumentNation) ? null : new XElement("Ausstellungsstaat", g.DocumentNation.Trim().ToUpperInvariant()))));
            }
            entries.Add(groupEl);
        }

        var xdoc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("Gaesteverzeichnis",
                new XAttribute("rechtsgrundlage", "MeldeG §§ 5, 10"),
                new XAttribute("elektronisch", settings.ElectronicRegisterEnabled ? "true" : "false"),
                new XAttribute("gemeindekennzahl", settings.MunicipalityCode!.Trim()),
                new XAttribute("beherbergungsbetrieb", settings.AccommodationName!.Trim()),
                new XAttribute("zeitraumVon", context.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XAttribute("zeitraumBis", context.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                entries));

        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString();
        var docId = $"at-gaesteverzeichnis-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: AustriaComplianceRegistration.CountryCode,
            ObligationId: AustriaComplianceRegistration.GaesteverzeichnisObligationId,
            Format: Format,
            FileName: $"gaesteverzeichnis-at-{context.PeriodFrom:yyyy-MM-dd}.xml",
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: totalGuests,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["municipalityCode"] = settings.MunicipalityCode!.Trim(),
                ["staysIncluded"] = stays.Count,
                ["guestRecords"] = totalGuests,
                ["collectiveGroupSheets"] = collectiveSheets,
                ["retentionYears"] = 7,
                ["transmissionMode"] = "dry-run"
            });
    }

    public static IEnumerable<ComplianceStaySnapshot> GetArrivalsInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate >= context.PeriodFrom && s.ArrivalDate <= context.PeriodTo)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);
}
