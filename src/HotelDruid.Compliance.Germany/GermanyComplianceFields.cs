using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// Canonical field keys stored in ClientStorageModel.ComplianceFields for Germany obligations.
/// Core guest fields (LastName, FirstName, DateOfBirth, Nationality, DocumentNumber, Nation, City)
/// are reused directly without duplication.
/// </summary>
public static class GermanyComplianceFields
{
    public const string MeldescheinMode = "de.meldeschein.mode";
    public const string PaymentReference = "de.meldeschein.paymentRef";
    public const string IdCheckNote = "de.meldeschein.idCheckNote";
    public const string AccompanyingForeignCount = "de.meldeschein.accompanyingForeignCount";
    public const string TourGroupForeignCount = "de.meldeschein.tourGroupForeignCount";
    public const string TourGroupNationality = "de.meldeschein.tourGroupNationality";
    public const string ResidenceAddress = "de.meldeschein.address";
    public const string CityTaxExemptionCode = "de.cityTax.exemptionCode";

    public static readonly IReadOnlyList<ComplianceFieldRequirement> MeldescheinGuestFields =
    [
        new("LastName", "guest", "Last name (Familienname)", "Foreign guest surname (§ 30 Abs. 2 Nr. 2 BMG).", true),
        new("FirstName", "guest", "First name (Vorname)", "Foreign guest given name (§ 30 Abs. 2 Nr. 3 BMG).", true),
        new("DateOfBirth", "guest", "Date of birth (Geburtsdatum)", "Foreign guest birth date (§ 30 Abs. 2 Nr. 4 BMG).", true, "yyyy-MM-dd"),
        new("Nationality", "guest", "Nationality (Staatsangehörigkeit)", "ISO-2 or nationality code (§ 30 Abs. 2 Nr. 5 BMG). German nationals are exempt since 1 Jan 2025.", true, "ISO-2 (e.g. FR, US, DE)"),
        new("Nation", "guest", "Country of residence (Land)", "Country part of guest home address (§ 30 Abs. 2 Nr. 6 BMG).", true, "ISO-2"),
        new("City", "guest", "City of residence (Ort)", "City part of guest home address (§ 30 Abs. 2 Nr. 6 BMG).", true),
        new(ResidenceAddress, "guest", "Street & postal code (Anschrift)", "Full street and postal code for § 30 Abs. 2 Nr. 6 BMG (e.g. Rue de Rivoli 12, 75001).", true, "Street No, PostalCode", StoredInComplianceBag: true),
        new("DocumentNumber", "guest", "Passport / ID serial number (Seriennummer)", "Valid passport or passport substitute number (§ 30 Abs. 2 Nr. 8 BMG).", true),
        new(MeldescheinMode, "guest", "Meldeschein mode", "paper (§ 29 Abs. 2), electronic-sca (§ 29 Abs. 5 Nr. 1), or electronic-eid (§ 29 Abs. 5 Nr. 2/3).", false, "paper | electronic-sca | electronic-eid", StoredInComplianceBag: true),
        new(PaymentReference, "guest", "Payment reference (Zuordnungsnummer)", "Required for electronic-sca mode (§ 30 Abs. 2 Satz 5 BMG).", false, "SCA payment ref", StoredInComplianceBag: true),
        new(IdCheckNote, "guest", "ID verification note", "Optional note on deviations or missing valid ID (§ 30 Abs. 2 Satz 3–4 BMG).", false, "Optional", StoredInComplianceBag: true),
        new(AccompanyingForeignCount, "guest", "Accompanying foreign family count", "Optional count of accompanying foreign spouse/partner/minor children (§ 29 Abs. 2 Satz 2 BMG).", false, "0..99", StoredInComplianceBag: true),
        new(TourGroupForeignCount, "guest", "Tour group foreign count (>10)", "Optional count of foreign tour group members when guest is tour leader (§ 29 Abs. 2 Satz 3 BMG).", false, "0..999", StoredInComplianceBag: true),
        new(TourGroupNationality, "guest", "Tour group nationality", "Nationality of foreign tour group members if TourGroupForeignCount > 0.", false, "ISO-2", StoredInComplianceBag: true)
    ];

    public static readonly IReadOnlyList<ComplianceFieldRequirement> BeherbergungsstatistikGuestFields =
    [
        new("Nation", "guest", "Country of residence (Herkunftsland)", "Guest country of permanent residence for BeherbStatG § 4 Nr. 1 origin breakdown.", true, "ISO-2 (e.g. DE, NL, CH, US)")
    ];

    public static readonly IReadOnlyList<ComplianceFieldRequirement> CityTaxGuestFields =
    [
        new(CityTaxExemptionCode, "guest", "City tax / Kurtaxe exemption code", "Optional municipal exemption code (e.g. BERUFLICH, KURBEFREIT, MINDERJAEHRIG). Leave blank if taxable.", false, "Municipal code", StoredInComplianceBag: true)
    ];

    public static string? GetBag(ComplianceGuestSnapshot guest, string key)
        => guest.ComplianceFields.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;

    public static bool IsGermanNational(string? nationality)
    {
        var n = (nationality ?? "").Trim().ToUpperInvariant();
        return n is "DE" or "DEU" or "GERMANY" or "DEUTSCHLAND" or "DEUTSCH";
    }
}
