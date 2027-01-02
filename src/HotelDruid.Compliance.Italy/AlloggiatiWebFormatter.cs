using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Generates Polizia di Stato Alloggiati Web fixed-width 168-character schedina files
/// per D.M. 7 gennaio 2013 (updated D.M. 16 settembre 2021).
/// Strict validation ("empty is empty"): never invents placeholder values.
/// Live SOAP transmission is parked (dry-run only).
/// </summary>
public static partial class AlloggiatiWebFormatter
{
    public const int RecordLength = 168;
    public const string OfficialSpecUrl = "https://alloggiatiweb.poliziadistato.it/portalealloggiati/Download/Manuali/CREAFILE.pdf";

    private static readonly HashSet<string> ValidRoles = new(StringComparer.Ordinal) { "16", "17", "18", "19", "20" };
    private static readonly HashSet<string> DocumentRequiredRoles = new(StringComparer.Ordinal) { "16", "17", "18" };

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Italy?.AlloggiatiWeb;
        var cfgErr = ItalyComplianceRegistration.ValidateAlloggiati(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.AlloggiatiObligationId,
                "hotel",
                "system",
                "Hotel configuration",
                "Compliance.Italy.AlloggiatiWeb",
                cfgErr));
        }

        foreach (var stay in GetArrivalsInPeriod(context))
        {
            if (stay.DepartureDate <= stay.ArrivalDate)
            {
                missing.Add(new ComplianceMissingItem(
                    ItalyComplianceRegistration.AlloggiatiObligationId,
                    "stay",
                    stay.BookingId,
                    $"Booking {stay.BookingId}",
                    "DepartureDate",
                    "Departure date must be after arrival date."));
            }

            if (stay.Guests.Count == 0)
            {
                missing.Add(new ComplianceMissingItem(
                    ItalyComplianceRegistration.AlloggiatiObligationId,
                    "stay",
                    stay.BookingId,
                    $"Booking {stay.BookingId}",
                    "Guests",
                    "Booking has no assigned guest profile for Alloggiati Web registration."));
                continue;
            }

            foreach (var guest in stay.Guests)
                ValidateGuest(stay, guest, missing);
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var stays = GetArrivalsInPeriod(context).ToList();
        var lines = new List<string>();

        foreach (var stay in stays)
        {
            var nights = Math.Clamp(stay.DepartureDate.DayNumber - stay.ArrivalDate.DayNumber, 1, 30);
            foreach (var guest in OrderGuestsForSchedina(stay.Guests))
            {
                var line = FormatRecord(stay, guest, nights);
                if (line.Length != RecordLength)
                    throw new InvalidOperationException($"Alloggiati Web record length mismatch: expected {RecordLength}, got {line.Length}.");
                lines.Add(line);
            }
        }

        // Official Polizia di Stato CREAFILE.pdf pp. 6-7: CRLF after every line EXCEPT the last line.
        var content = lines.Count == 0 ? string.Empty : string.Join("\r\n", lines);
        var docId = $"it-alloggiati-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"alloggiati-{context.PeriodFrom:yyyy-MM-dd}.txt";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: ItalyComplianceRegistration.CountryCode,
            ObligationId: ItalyComplianceRegistration.AlloggiatiObligationId,
            Format: "alloggiati-web-fixed-168",
            FileName: fileName,
            ContentType: "text/plain; charset=iso-8859-1",
            Content: content,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: lines.Count,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["structureCode"] = context.Configuration.Compliance?.Italy?.AlloggiatiWeb?.StructureCode,
                ["staysIncluded"] = stays.Count,
                ["guestRecords"] = lines.Count,
                ["recordLength"] = RecordLength,
                ["transmissionMode"] = "dry-run"
            });
    }

    /// <summary>
    /// Orders guests per Polizia di Stato CREAFILE.pdf p. 6: Capo Famiglia (17) immediately before Familiari (19),
    /// and Capo Gruppo (18) immediately before Membri di Gruppo (20).
    /// </summary>
    public static IReadOnlyList<ComplianceGuestSnapshot> OrderGuestsForSchedina(IReadOnlyList<ComplianceGuestSnapshot> guests)
    {
        static int RoleOrder(ComplianceGuestSnapshot g)
        {
            var r = ItalyComplianceFields.GetBag(g, ItalyComplianceFields.GuestRole);
            return r switch
            {
                "16" => 0,
                "17" => 1,
                "19" => 2,
                "18" => 3,
                "20" => 4,
                _ => 5
            };
        }

        return guests.OrderBy(RoleOrder).ToList();
    }

    private static IEnumerable<ComplianceStaySnapshot> GetArrivalsInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate >= context.PeriodFrom
                        && s.ArrivalDate <= context.PeriodTo)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    private static void ValidateGuest(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest, List<ComplianceMissingItem> missing)
    {
        var label = FormatGuestLabel(stay, guest);
        void Add(string field, string msg) => missing.Add(new ComplianceMissingItem(
            ItalyComplianceRegistration.AlloggiatiObligationId, "guest", guest.ClientId, label, field, msg));

        if (string.IsNullOrWhiteSpace(guest.LastName))
            Add("LastName", "Missing guest last name (Cognome).");
        if (string.IsNullOrWhiteSpace(guest.FirstName))
            Add("FirstName", "Missing guest first name (Nome).");
        if (NormalizeGender(guest.Gender) is null)
            Add("Gender", "Missing or invalid guest gender (must be M/1 or F/2).");
        if (!guest.DateOfBirth.HasValue)
            Add("DateOfBirth", "Missing guest date of birth (Data di nascita).");

        var role = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.GuestRole);
        if (role is null || !ValidRoles.Contains(role))
            Add(ItalyComplianceFields.GuestRole, "Missing or invalid Alloggiati guest role (must be 16, 17, 18, 19, or 20).");

        var birthNation = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthNationCode);
        if (birthNation is null || !NineDigitCodeRegex().IsMatch(birthNation))
            Add(ItalyComplianceFields.BirthNationCode, "Missing or invalid 9-digit birth state code (Stato di nascita).");

        if (string.Equals(birthNation, ItalyComplianceFields.ItalyStateCode, StringComparison.Ordinal))
        {
            var birthPlace = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthPlaceCode);
            if (birthPlace is null || !NineDigitCodeRegex().IsMatch(birthPlace))
                Add(ItalyComplianceFields.BirthPlaceCode, "Missing or invalid 9-digit Italian birth municipality code (Comune di nascita).");
            if (string.IsNullOrWhiteSpace(guest.BirthRegion) || !TwoLetterRegex().IsMatch(guest.BirthRegion.Trim()))
                Add("BirthRegion", "Missing or invalid 2-letter Italian birth province code (Provincia di nascita).");
        }

        var citizenship = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CitizenshipCode);
        if (citizenship is null || !NineDigitCodeRegex().IsMatch(citizenship))
            Add(ItalyComplianceFields.CitizenshipCode, "Missing or invalid 9-digit citizenship code (Cittadinanza).");

        if (role is not null && DocumentRequiredRoles.Contains(role))
        {
            var docType = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.DocumentTypeCode);
            if (docType is null || docType.Length > 5)
                Add(ItalyComplianceFields.DocumentTypeCode, "Missing or invalid 5-char document type code (Tipo documento, e.g. IDENT, PASOR) required for role " + role + ".");
            if (string.IsNullOrWhiteSpace(guest.DocumentNumber))
                Add("DocumentNumber", "Missing identity document number (Numero documento) required for role " + role + ".");
            var issuePlace = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.DocumentIssuePlaceCode);
            if (issuePlace is null || !NineDigitCodeRegex().IsMatch(issuePlace))
                Add(ItalyComplianceFields.DocumentIssuePlaceCode, "Missing or invalid 9-digit document issuing place code (Luogo rilascio) required for role " + role + ".");
        }
    }

    private static string FormatRecord(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest, int nights)
    {
        var role = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.GuestRole)!;
        var arrival = stay.ArrivalDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var permanence = nights.ToString("00", CultureInfo.InvariantCulture);
        var surname = PadFixed(NormalizeAscii(guest.LastName!), 50);
        var firstName = PadFixed(NormalizeAscii(guest.FirstName!), 30);
        var gender = NormalizeGender(guest.Gender)!;
        var dob = guest.DateOfBirth!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        var birthNation = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthNationCode)!;
        var bornInItaly = string.Equals(birthNation, ItalyComplianceFields.ItalyStateCode, StringComparison.Ordinal);
        var birthPlace = bornInItaly
            ? PadFixed(ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthPlaceCode)!, 9)
            : new string(' ', 9);
        var birthProvince = bornInItaly
            ? PadFixed(NormalizeAscii(guest.BirthRegion!), 2)
            : new string(' ', 2);

        var citizenship = PadFixed(ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CitizenshipCode)!, 9);

        string docType;
        string docNumber;
        string docIssuePlace;
        if (DocumentRequiredRoles.Contains(role))
        {
            docType = PadFixed(NormalizeAscii(ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.DocumentTypeCode)!), 5);
            docNumber = PadFixed(NormalizeAscii(guest.DocumentNumber!), 20);
            docIssuePlace = PadFixed(ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.DocumentIssuePlaceCode)!, 9);
        }
        else
        {
            docType = new string(' ', 5);
            docNumber = new string(' ', 20);
            docIssuePlace = new string(' ', 9);
        }

        // Exact 168-char layout: 2+10+2+50+30+1+10+9+2+9+9+5+20+9 = 168
        return string.Concat(
            role,
            arrival,
            permanence,
            surname,
            firstName,
            gender,
            dob,
            birthPlace,
            birthProvince,
            PadFixed(birthNation, 9),
            citizenship,
            docType,
            docNumber,
            docIssuePlace);
    }

    private static string? NormalizeGender(string? gender)
    {
        var g = (gender ?? "").Trim().ToUpperInvariant();
        return g switch
        {
            "M" or "MALE" or "1" or "UOMO" or "MASCHIO" => "1",
            "F" or "FEMALE" or "2" or "DONNA" or "FEMMINA" => "2",
            _ => null
        };
    }

    private static string PadFixed(string value, int length)
        => value.Length >= length ? value[..length] : value.PadRight(length, ' ');

    private static string NormalizeAscii(string value)
    {
        var normalized = value.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark)
                continue;
            if (ch >= 32 && ch <= 126)
                sb.Append(ch);
            else if (ch == '\t' || ch == '\r' || ch == '\n')
                sb.Append(' ');
        }
        return sb.ToString();
    }

    private static string FormatGuestLabel(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest)
    {
        var name = string.Join(' ', new[] { guest.FirstName, guest.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(name) ? $"Booking {stay.BookingId} / Guest {guest.ClientId}" : $"{name} (Booking {stay.BookingId})";
    }

    [GeneratedRegex(@"^\d{9}$")]
    private static partial Regex NineDigitCodeRegex();

    [GeneratedRegex(@"^[A-Za-z]{2}$")]
    private static partial Regex TwoLetterRegex();
}
