using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.UnitedKingdom;

public static class UkComplianceFields
{
    public const string NextDestination = "gb.next_destination";
    public const string VisitorLevyExemptionCode = "gb.visitor_levy_exemption";

    public static bool IsBritishOrIrish(string? nationality)
    {
        if (string.IsNullOrWhiteSpace(nationality)) return false;
        var v = nationality.Trim().ToUpperInvariant();
        return v is "GB" or "UK" or "GBR" or "BRITISH" or "IE" or "IRL" or "IRISH" or "IRELAND";
    }

    public static IReadOnlyList<ComplianceFieldRequirement> HotelRecordsGuestFields { get; } =
    [
        new("LastName", "guest", "Surname", "Full name required for every guest aged 16+ (SI 1972/1689 Art. 4).", true),
        new("FirstName", "guest", "Forename", "Full name required for every guest aged 16+.", true),
        new("DateOfBirth", "guest", "Date of birth", "Used to determine age >= 16 threshold under SI 1972/1689.", true),
        new("Nationality", "guest", "Nationality (ISO-2)", "Required for all guests aged 16+; non-British/non-Irish guests must also provide passport & next destination.", true, "FR"),
        new("DocumentNumber", "guest", "Passport / registration certificate number", "Required for non-British/non-Irish guests aged 16+ (SI 1972/1689 Art. 4(2)).", false),
        new("DocumentCity", "guest", "Place of issue of passport", "Required for non-British/non-Irish guests aged 16+.", false),
        new(NextDestination, "guest", "Next destination (on departure)", "Required on or before departure for non-British/non-Irish guests aged 16+ (SI 1972/1689 Art. 4(2)(b)).", false, "London / Paris")
    ];

    public static IReadOnlyList<ComplianceFieldRequirement> VisitorLevyGuestFields { get; } =
    [
        new(VisitorLevyExemptionCode, "guest", "Visitor Levy Exemption Code", "Optional exemption code matching the local authority rate table (e.g. DISABILITY_BENEFIT).", false)
    ];

    public static string? GetBag(ComplianceGuestSnapshot guest, string key)
        => guest.ComplianceFields is not null && guest.ComplianceFields.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;
}
