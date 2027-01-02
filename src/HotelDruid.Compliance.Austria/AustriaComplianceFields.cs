using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

public static class AustriaComplianceFields
{
    public const string GroupLeaderFlag = "at.group_leader";
    public const string TravelGroupName = "at.travel_group_name";
    public const string OrtstaxeExemptionCode = "at.ortstaxe_exemption";

    public static IReadOnlyList<ComplianceFieldRequirement> GaesteverzeichnisGuestFields { get; } =
    [
        new("LastName", "guest", "Last name (Familienname)", "Guest family name (§ 10 MeldeG).", true),
        new("FirstName", "guest", "First name (Vorname)", "Guest given name (§ 10 MeldeG).", true),
        new("DateOfBirth", "guest", "Date of birth (Geburtsdatum)", "Required for Austrian Gästeverzeichnis.", true),
        new("Nationality", "guest", "Nationality (ISO-2)", "Determines travel document requirement for non-Austrian guests (§ 10 Abs. 2 MeldeG).", true, "DE"),
        new("Nation", "guest", "Country of residence", "Permanent residence country.", true, "DE"),
        new("DocumentNumber", "guest", "Travel document number", "Required for non-Austrian guests (§ 10 Abs. 2 MeldeG).", false),
        new(GroupLeaderFlag, "guest", "Reisegruppe Leader (true/false)", "Set 'true' for the leader of a collective guest sheet (§ 10 Abs. 1a MeldeG).", false, "true"),
        new(TravelGroupName, "guest", "Reisegruppe Name", "Optional tour group name for collective guest sheets.", false)
    ];

    public static IReadOnlyList<ComplianceFieldRequirement> BeherbergungsstatistikGuestFields { get; } =
    [
        new("Nation", "guest", "Country of residence (ISO-2)", "Required by Statistik Austria to aggregate monthly arrivals and nights by origin.", true, "AT")
    ];

    public static IReadOnlyList<ComplianceFieldRequirement> OrtstaxeGuestFields { get; } =
    [
        new(OrtstaxeExemptionCode, "guest", "Ortstaxe Exemption Code", "Optional municipal exemption code (e.g. MINORS, UNDER15, LONGSTAY).", false, "UNDER15")
    ];

    public static string? GetBag(ComplianceGuestSnapshot guest, string key)
        => guest.ComplianceFields is not null && guest.ComplianceFields.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;
}
