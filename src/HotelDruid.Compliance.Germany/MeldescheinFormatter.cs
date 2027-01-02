using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// Generates machine-readable German Meldeschein registers per §§ 29–30 BMG
/// (including the BEG IV exemption of German nationals effective 1 January 2025,
/// electronic procedures under § 29 Abs. 5 BMG, and machine-readable availability
/// under § 30 Abs. 4 Nr. 2 BMG).
/// Strict validation ("empty is empty"): never invents placeholder values.
/// </summary>
public static class MeldescheinFormatter
{
    public const string OfficialSpecUrl = "https://www.gesetze-im-internet.de/bmg/__30.html";

    private static readonly HashSet<string> ValidModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "paper", "electronic-sca", "electronic-eid"
    };

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Germany?.Meldeschein;
        var cfgErr = GermanyComplianceRegistration.ValidateMeldeschein(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.MeldescheinObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Germany.Meldeschein", cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.MeldescheinObligationId,
                "period", "period", "Reporting period", "PeriodTo", "PeriodTo must be on or after PeriodFrom."));
        }

        foreach (var stay in GetArrivalsInPeriod(context))
        {
            if (stay.DepartureDate <= stay.ArrivalDate)
            {
                missing.Add(new ComplianceMissingItem(
                    GermanyComplianceRegistration.MeldescheinObligationId,
                    "stay", stay.BookingId, $"Booking {stay.BookingId}", "DepartureDate",
                    "Departure date must be after arrival date."));
            }

            if (stay.Guests.Count == 0)
            {
                missing.Add(new ComplianceMissingItem(
                    GermanyComplianceRegistration.MeldescheinObligationId,
                    "stay", stay.BookingId, $"Booking {stay.BookingId}", "Guests",
                    "Booking has no assigned guest profile to determine BMG Meldeschein obligation."));
                continue;
            }

            foreach (var guest in stay.Guests)
                ValidateGuest(stay, guest, settings, missing);
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Germany!.Meldeschein!;
        var stays = GetArrivalsInPeriod(context).ToList();
        var exemptedGermanCount = 0;
        var foreignRecords = new List<XElement>();

        foreach (var stay in stays)
        {
            foreach (var guest in stay.Guests)
            {
                if (GermanyComplianceFields.IsGermanNational(guest.Nationality))
                {
                    exemptedGermanCount++;
                    continue;
                }

                var mode = (GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.MeldescheinMode) ?? "paper").ToLowerInvariant();
                var address = GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.ResidenceAddress)!;
                var paymentRef = GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.PaymentReference);
                var idCheckNote = GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.IdCheckNote);
                var familyCount = ParseNonNegativeInt(GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.AccompanyingForeignCount)) ?? 0;
                var groupCount = ParseNonNegativeInt(GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.TourGroupForeignCount)) ?? 0;
                var groupNat = GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.TourGroupNationality) ?? "";

                var el = new XElement("meldeschein",
                    new XAttribute("bookingId", stay.BookingId),
                    new XAttribute("clientId", guest.ClientId),
                    new XElement("verfahren", mode),
                    new XElement("ankunft", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("abreise", stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("familienname", guest.LastName!.Trim()),
                    new XElement("vorname", guest.FirstName!.Trim()),
                    new XElement("geburtsdatum", guest.DateOfBirth!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("staatsangehoerigkeit", guest.Nationality!.Trim().ToUpperInvariant()),
                    new XElement("anschrift",
                        new XElement("strassePlz", address),
                        new XElement("ort", guest.City!.Trim()),
                        new XElement("land", guest.Nation!.Trim().ToUpperInvariant())),
                    new XElement("passnummer", guest.DocumentNumber!.Trim()),
                    new XElement("mitreisendeFamilie", familyCount),
                    new XElement("reisegruppeAnzahl", groupCount),
                    new XElement("reisegruppeStaatsangehoerigkeit", groupNat.ToUpperInvariant()),
                    new XElement("zahlungsreferenz", paymentRef ?? ""),
                    new XElement("ausweisvermerk", idCheckNote ?? ""),
                    new XElement("aufbewahrenBis", stay.DepartureDate.AddYears(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("loeschenSpaetestens", stay.DepartureDate.AddYears(1).AddMonths(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

                foreignRecords.Add(el);
            }
        }

        var root = new XElement("meldescheinRegister",
            new XAttribute("spec", "BMG-29-30-BEG-IV"),
            new XElement("beherbergungsstaette", settings.AccommodationName!.Trim()),
            new XElement("meldebehoerde", settings.LocalAuthorityName?.Trim() ?? ""),
            new XElement("zeitraumVon", context.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement("zeitraumBis", context.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement("meldescheine", foreignRecords));

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString(SaveOptions.None).Replace("\r\n", "\n") + "\n";

        var docId = $"de-meldeschein-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"meldeschein-{context.PeriodFrom:yyyy-MM-dd}.xml";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: GermanyComplianceRegistration.CountryCode,
            ObligationId: GermanyComplianceRegistration.MeldescheinObligationId,
            Format: "de-bmg-meldeschein-xml",
            FileName: fileName,
            ContentType: "application/xml; charset=utf-8",
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: foreignRecords.Count,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["accommodationName"] = settings.AccommodationName!.Trim(),
                ["foreignGuestRecords"] = foreignRecords.Count,
                ["exemptedGermanNationals"] = exemptedGermanCount,
                ["retentionRule"] = "1 year from departure; destroy within 3 months thereafter (§ 30 Abs. 4 BMG)"
            });
    }

    internal static IEnumerable<ComplianceStaySnapshot> GetArrivalsInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate >= context.PeriodFrom
                        && s.ArrivalDate <= context.PeriodTo)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    private static void ValidateGuest(
        ComplianceStaySnapshot stay,
        ComplianceGuestSnapshot guest,
        GermanyMeldescheinSettingsDto? settings,
        List<ComplianceMissingItem> missing)
    {
        var label = FormatGuestLabel(stay, guest);
        void Add(string field, string msg) => missing.Add(new ComplianceMissingItem(
            GermanyComplianceRegistration.MeldescheinObligationId, "guest", guest.ClientId, label, field, msg));

        if (string.IsNullOrWhiteSpace(guest.Nationality))
        {
            Add("Nationality", "Missing guest nationality (required to determine BMG § 29 Abs. 2 foreign-guest Meldeschein obligation).");
            return;
        }

        // BEG IV (since 1 Jan 2025): German nationals are exempt from the hotel Meldeschein under § 29 Abs. 2 BMG.
        if (GermanyComplianceFields.IsGermanNational(guest.Nationality))
            return;

        if (string.IsNullOrWhiteSpace(guest.LastName))
            Add("LastName", "Missing foreign guest last name (Familienname, § 30 Abs. 2 Nr. 2 BMG).");
        if (string.IsNullOrWhiteSpace(guest.FirstName))
            Add("FirstName", "Missing foreign guest first name (Vorname, § 30 Abs. 2 Nr. 3 BMG).");
        if (!guest.DateOfBirth.HasValue)
            Add("DateOfBirth", "Missing foreign guest date of birth (Geburtsdatum, § 30 Abs. 2 Nr. 4 BMG).");
        if (string.IsNullOrWhiteSpace(guest.Nation))
            Add("Nation", "Missing foreign guest country of residence (§ 30 Abs. 2 Nr. 6 BMG).");
        if (string.IsNullOrWhiteSpace(guest.City))
            Add("City", "Missing foreign guest city of residence (§ 30 Abs. 2 Nr. 6 BMG).");
        if (GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.ResidenceAddress) is null)
            Add(GermanyComplianceFields.ResidenceAddress, "Missing foreign guest street and postal code (Anschrift, § 30 Abs. 2 Nr. 6 BMG).");
        if (string.IsNullOrWhiteSpace(guest.DocumentNumber))
            Add("DocumentNumber", "Missing valid passport or passport substitute serial number (§ 30 Abs. 2 Nr. 8 BMG).");

        var mode = (GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.MeldescheinMode) ?? "paper").ToLowerInvariant();
        if (!ValidModes.Contains(mode))
            Add(GermanyComplianceFields.MeldescheinMode, "Invalid Meldeschein mode (must be paper, electronic-sca, or electronic-eid).");
        else if (mode != "paper" && settings?.ElectronicProcedureEnabled != true)
            Add(GermanyComplianceFields.MeldescheinMode, $"Electronic Meldeschein mode '{mode}' requires Compliance.Germany.Meldeschein.ElectronicProcedureEnabled = true.");

        if (mode == "electronic-sca" && GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.PaymentReference) is null)
            Add(GermanyComplianceFields.PaymentReference, "Electronic SCA Meldeschein (§ 29 Abs. 5 Nr. 1 BMG) requires the purpose-bound payment reference (Zuordnungsnummer).");

        var groupRaw = GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.TourGroupForeignCount);
        if (groupRaw is not null)
        {
            var groupCount = ParseNonNegativeInt(groupRaw);
            if (groupCount is null)
                Add(GermanyComplianceFields.TourGroupForeignCount, "TourGroupForeignCount must be a non-negative integer.");
            else if (groupCount > 0 && GermanyComplianceFields.GetBag(guest, GermanyComplianceFields.TourGroupNationality) is null)
                Add(GermanyComplianceFields.TourGroupNationality, "TourGroupNationality is required when TourGroupForeignCount > 0 (§ 29 Abs. 2 Satz 3 BMG).");
        }
    }

    private static int? ParseNonNegativeInt(string? raw)
        => int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    private static string FormatGuestLabel(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest)
    {
        var name = string.Join(' ', new[] { guest.FirstName, guest.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(name) ? $"Booking {stay.BookingId} / Guest {guest.ClientId}" : $"{name} (Booking {stay.BookingId})";
    }
}
