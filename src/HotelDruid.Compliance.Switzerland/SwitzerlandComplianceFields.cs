using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Switzerland;

public static class SwitzerlandComplianceFields
{
    public const string KeyKurtaxeExemption = "ch.kurtaxe_exemption";

    public static bool IsSwissNational(string? nationality)
    {
        if (string.IsNullOrWhiteSpace(nationality)) return false;
        var v = nationality.Trim().ToUpperInvariant();
        return v is "CH" or "CHE" or "SWITZERLAND" or "SCHWEIZ" or "SUISSE" or "SVIZZERA";
    }

    public static IReadOnlyList<ComplianceFieldRequirement> MeldescheinGuestFields { get; } =
    [
        new("LastName", "guest", "Last name (Nachname / Nom)", "Guest family name for cantonal Meldeschein (AIG Art. 16 / VZAE Art. 18).", true),
        new("FirstName", "guest", "First name (Vorname / Prénom)", "Guest given name.", true),
        new("DateOfBirth", "guest", "Date of birth", "Required on Swiss cantonal registration forms.", true),
        new("Nationality", "guest", "Nationality (ISO-2)", "Determines foreign-guest status under AIG Art. 16 / VZAE Art. 18 (or all guests in Ticino).", true, "FR"),
        new("DocumentType", "guest", "ID / Passport type", "Passport or national ID card type for foreign guests.", true, "PASSPORT"),
        new("DocumentNumber", "guest", "ID / Passport number", "Passport or national ID card number.", true),
        new("Nation", "guest", "Country of residence", "Permanent residence country.", true, "FR"),
        new("City", "guest", "City of residence", "Permanent residence city / municipality.", false)
    ];

    public static IReadOnlyList<ComplianceFieldRequirement> HestaGuestFields { get; } =
    [
        new("Nation", "guest", "Country of residence (ISO-2)", "Required by BFS HESTA to aggregate monthly arrivals and overnight stays by guest country of origin.", true, "CH")
    ];

    public static IReadOnlyList<ComplianceFieldRequirement> QrBillFields { get; } =
    [
        new("CreditorQrIban", "hotel", "Swiss QR-IBAN / IBAN", "21-character CH/LI IBAN or QR-IBAN (IID 30000-31999 for QRR).", true),
        new("CreditorStructuredAddress", "hotel", "Structured creditor address (Type S)", "Mandatory under SIX Swiss Payment Standards v2.3 from 21 Nov 2025: Name, Street, Building, Postal Code, Town, Country.", true)
    ];

    public static IReadOnlyList<ComplianceFieldRequirement> KurtaxeGuestFields { get; } =
    [
        new("DateOfBirth", "guest", "Date of birth", "Used to verify child age exemptions.", false),
        new(KeyKurtaxeExemption, "guest", "Kurtaxe / Taxe de séjour exemption code", "Optional exemption code matching the hotel's runtime rate table (e.g. CHILD_UNDER_12, TAX_DOMICILE_GE).", false, "CHILD_UNDER_12")
    ];
}
